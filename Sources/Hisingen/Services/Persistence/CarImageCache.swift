import Foundation
@testable import HisingenSupport

final class CarImageCache: @unchecked Sendable {
    static let shared = CarImageCache()

    // Deliberately NOT recorded in APIDiagnosticLogStore: CDN image fetches are
    // high-volume, low-diagnostic-value traffic, and failures already surface as a
    // missing render plus a unified-log entry here.

    private let database: VehicleDatabase
    private let lock = NSLock()
    private let ioQueue = DispatchQueue(label: "com.hisingen.image-cache-io", qos: .utility)
    // Raw source bytes are capped so a long session switching vehicles/angles cannot pin
    // hundreds of MB (each entry is up to the 5 MB download cap); entries evict
    // least-recently-used past the budget, mirroring VehicleArtworkStore's bounded tier.
    private static let memoryCacheByteBudget = 32 * 1024 * 1024
    private var memoryCache: [String: Data] = [:]
    private var memoryCacheRecency: [String] = []
    private var memoryCacheBytes = 0

    /// Counts the erases that reached each vehicle (and the whole fleet), under `lock`. A read or a
    /// queued write notes the count before it starts and compares afterwards: if an erase landed
    /// in between, what it holds belongs to data the reader deleted and must not be put back.
    private var fleetEraseEpoch: UInt64 = 0
    private var vehicleEraseEpochs: [String: UInt64] = [:]

    private struct EraseEpoch: Equatable {
        let fleet: UInt64
        let vehicle: UInt64
    }

    /// Sentinel SQLite angle for the bare primary image (no `_angle` suffix). Angle 0 is a
    /// real `CarRenderAngle.sideProfile` row; aliasing it made SQLite fallback reads return
    /// the wrong-angle render as the side profile. -1 is already the interior sentinel.
    private static let primaryImageSQLiteAngle = -2

    init(database: VehicleDatabase = .shared) {
        self.database = database
        _ = Self.legacyFileTierRemoval
    }

    /// Releases before the SQLite image tier kept JPEGs under Caches. Nothing reads or writes
    /// them now, and a missing render is downloaded again, so the folder is deleted once per
    /// process instead of being migrated.
    private static let legacyFileTierRemoval: Void = {
        guard let base = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first else { return }
        let folder = base.appendingPathComponent("Hisingen/CarImages", isDirectory: true)
        guard FileManager.default.fileExists(atPath: folder.path) else { return }
        DispatchQueue.global(qos: .utility).async { try? FileManager.default.removeItem(at: folder) }
    }()

    /// Everything the Car tab's hero draws from, read together so the view never queries the
    /// image tier from inside `body`.
    struct HeroArtwork: Sendable, Equatable {
        /// The VIN the artwork was read for, so a view that has moved to another vehicle can
        /// tell the bytes are not its own.
        var vin = ""
        var exterior: [Int: Data] = [:]
        var interior: Data?
        var isLoaded = false

        /// Compares byte counts, as `VehiclePresentationRequest` does: the cache hands back the
        /// same buffer, and comparing megabytes on every refresh would cost more than it saves.
        static func == (lhs: HeroArtwork, rhs: HeroArtwork) -> Bool {
            lhs.vin == rhs.vin
                && lhs.isLoaded == rhs.isLoaded
                && lhs.interior?.count == rhs.interior?.count
                && lhs.exterior.mapValues(\.count) == rhs.exterior.mapValues(\.count)
        }
    }

    /// Reads every stored exterior angle and the interior render for one vehicle on a
    /// background task. Each read is a memory hit or a single SQLite lookup, none of it on the
    /// caller's thread.
    func heroArtwork(for vin: String) async -> HeroArtwork {
        await Task.detached(priority: .userInitiated) { [self] in
            loadHeroArtwork(for: vin)
        }.value
    }

    /// The stored exterior angles for one vehicle, read off the main thread.
    func exteriorAngles(for vin: String) async -> Set<Int> {
        await Task.detached(priority: .userInitiated) { [self] in
            sanitizedVIN(vin).map(storedExteriorAngles) ?? []
        }.value
    }

    /// One render, read off the main thread: the requested angle, or the primary render without it.
    func displayImage(for vin: String, angle: Int? = nil) async -> Data? {
        await Task.detached(priority: .userInitiated) { [self] in
            angle.flatMap { image(for: vin, angle: $0) } ?? image(for: vin)
        }.value
    }

    private func storedExteriorAngles(for cleanVIN: String) -> Set<Int> {
        var angles = Set(database.images.vehicleImageAngles(for: cleanVIN))
        lock.lock()
        defer { lock.unlock() }
        let prefix = "\(cleanVIN)_angle"
        for key in memoryCache.keys where key.hasPrefix(prefix) {
            if let angle = Int(key.dropFirst(prefix.count)), angle >= 0 { angles.insert(angle) }
        }
        return angles
    }

    /// The synchronous body of ``heroArtwork(for:)``, for callers already off the main thread
    /// and for tests.
    func loadHeroArtwork(for vin: String) -> HeroArtwork {
        guard let cleanVIN = sanitizedVIN(vin) else { return HeroArtwork(vin: vin, isLoaded: true) }
        var exterior: [Int: Data] = [:]
        for angle in storedExteriorAngles(for: cleanVIN).sorted() {
            if let data = image(for: cleanVIN, angle: angle) { exterior[angle] = data }
        }
        return HeroArtwork(
            vin: vin, exterior: exterior,
            interior: interiorImage(for: cleanVIN), isLoaded: true
        )
    }

    func image(for vin: String, angle: Int? = nil) -> Data? {
        guard let cleanVIN = sanitizedVIN(vin) else { return nil }
        let key = angle.map { "\(cleanVIN)_angle\($0)" } ?? cleanVIN
        return read(key: key)
    }

    func save(_ data: Data, for vin: String, angle: Int? = nil) {
        guard let cleanVIN = sanitizedVIN(vin) else { return }
        let key = angle.map { "\(cleanVIN)_angle\($0)" } ?? cleanVIN
        write(data, key: key)
    }

    func interiorImage(for vin: String) -> Data? {
        guard let cleanVIN = sanitizedVIN(vin) else { return nil }
        return read(key: "\(cleanVIN)_interior")
    }

    func saveInterior(_ data: Data, for vin: String) {
        guard let cleanVIN = sanitizedVIN(vin) else { return }
        write(data, key: "\(cleanVIN)_interior")
    }

    private func sanitizedVIN(_ vin: String) -> String? {
        let cleanVIN = vin.normalizedVIN
        guard !cleanVIN.isEmpty else { return nil }
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "_-"))
        guard cleanVIN.unicodeScalars.allSatisfy({ allowed.contains($0) }),
              !cleanVIN.contains("/"), !cleanVIN.contains("..") else { return nil }
        return cleanVIN
    }

    // Callers hold `lock`.
    private func eraseEpoch(for vin: String) -> EraseEpoch {
        EraseEpoch(fleet: fleetEraseEpoch, vehicle: vehicleEraseEpochs[vin, default: 0])
    }

    private func read(key: String) -> Data? {
        lock.lock()
        if let mem = cachedBytes(forKey: key) {
            lock.unlock()
            return mem
        }
        let parts = parseKey(key)
        let epoch = parts.map { eraseEpoch(for: $0.vin) }
        lock.unlock()

        if let parts, let epoch {
            if let dbImage = database.images.loadVehicleImage(for: parts.vin, angle: parts.angle) {
                lock.lock()
                // The row was read before an erase that has since run: hand the bytes to this
                // caller, but do not put a deleted vehicle's picture back into memory.
                if eraseEpoch(for: parts.vin) == epoch {
                    store(dbImage.data, forKey: key)
                }
                lock.unlock()
                return dbImage.data
            }
        }

        return nil
    }

    private func write(_ data: Data, key: String) {
        guard !data.isEmpty else { return }

        lock.lock()
        store(data, forKey: key)
        let epoch = parseKey(key).map { eraseEpoch(for: $0.vin) }
        lock.unlock()

        if let epoch { persist(data, key: key, epoch: epoch) }
    }

    private func persist(_ data: Data, key: String, epoch: EraseEpoch) {
        guard let parts = parseKey(key) else { return }
        let database = self.database
        ioQueue.async { [self] in
            // A write queued before an erase would otherwise land after it and bring the
            // deleted picture back into the database.
            lock.lock()
            let stale = eraseEpoch(for: parts.vin) != epoch
            lock.unlock()
            guard !stale else { return }
            _ = database.images.saveVehicleImage(vin: parts.vin, angle: parts.angle, data: data)
        }
    }

    func waitUntilIdle() async {
        await withCheckedContinuation { continuation in
            ioQueue.async { continuation.resume() }
        }
    }

    /// Drops the in-memory bytes for one VIN (primary, all angles, interior). Called from the
    /// sign-out/clear path so a signed-out vehicle's renders stop pinning memory; the SQLite
    /// tier remains as the durable cache.
    ///
    /// An empty VIN names no vehicle and drops nothing: the fleet-wide drop is
    /// `dropAllMemoryCaches()`, so a blank identifier can never mean "every vehicle" one tier
    /// away from a database delete that reads it as a scoped no-op.
    func dropMemoryCache(for vin: String) {
        guard let cleanVIN = sanitizedVIN(vin) else { return }
        lock.lock()
        defer { lock.unlock() }
        let stale = memoryCache.keys.filter { $0 == cleanVIN || $0.hasPrefix("\(cleanVIN)_") }
        guard !stale.isEmpty else { return }
        for key in stale {
            memoryCacheBytes -= memoryCache[key]?.count ?? 0
            memoryCache.removeValue(forKey: key)
        }
        memoryCacheRecency.removeAll { stale.contains($0) }
    }

    /// The fleet-wide counterpart, named so that dropping every vehicle's renders is always a
    /// deliberate call.
    func dropAllMemoryCaches() {
        lock.lock()
        defer { lock.unlock() }
        memoryCache.removeAll()
        memoryCacheRecency.removeAll()
        memoryCacheBytes = 0
    }

    /// Removes every tier for one VIN: memory and the SQLite rows. Sign-out and "Erase local
    /// vehicle data" use this; dropping only the memory tier left the downloaded car photos
    /// readable in the database.
    func forget(vin: String) {
        guard let cleanVIN = sanitizedVIN(vin) else { return }
        lock.lock()
        vehicleEraseEpochs[cleanVIN, default: 0] &+= 1
        lock.unlock()
        dropMemoryCache(for: cleanVIN)
        // Behind every write already queued, so none of them runs after the delete.
        ioQueue.sync { _ = database.images.deleteVehicleImages(for: cleanVIN) }
    }

    /// Fleet-wide erase. `dropAllMemoryCaches` is the cheap memory-only form.
    func forgetAll() {
        lock.lock()
        fleetEraseEpoch &+= 1
        lock.unlock()
        dropAllMemoryCaches()
        ioQueue.sync { _ = database.images.deleteAllVehicleImages() }
    }

    // Callers hold `lock`.
    private func cachedBytes(forKey key: String) -> Data? {
        guard let data = memoryCache[key] else { return nil }
        memoryCacheRecency.removeAll { $0 == key }
        memoryCacheRecency.append(key)
        return data
    }

    // Callers hold `lock`. Evicts least-recently-used entries until the byte budget holds.
    private func store(_ data: Data, forKey key: String) {
        if let existing = memoryCache[key] {
            memoryCacheBytes -= existing.count
            memoryCacheRecency.removeAll { $0 == key }
        }
        memoryCache[key] = data
        memoryCacheBytes += data.count
        memoryCacheRecency.append(key)
        while memoryCacheBytes > Self.memoryCacheByteBudget, let oldest = memoryCacheRecency.first {
            memoryCacheRecency.removeFirst()
            if let evicted = memoryCache.removeValue(forKey: oldest) {
                memoryCacheBytes -= evicted.count
            }
        }
    }

    private func parseKey(_ key: String) -> (vin: String, angle: Int)? {
        if key.hasSuffix("_interior") {
            let vin = String(key.dropLast("_interior".count))
            guard !vin.isEmpty else { return nil }
            return (vin, -1)
        } else if let range = key.range(of: "_angle") {
            let vin = String(key[..<range.lowerBound])
            let angleStr = String(key[range.upperBound...])
            guard !vin.isEmpty else { return nil }
            guard let angle = Int(angleStr) else { return nil }
            return (vin, angle)
        } else {
            guard !key.isEmpty else { return nil }
            return (key, Self.primaryImageSQLiteAngle)
        }
    }

}
