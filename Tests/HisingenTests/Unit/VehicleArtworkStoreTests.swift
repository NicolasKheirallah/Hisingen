import Foundation
import ImageIO
import Testing
@testable import Hisingen
@testable import HisingenSupport

/// The decoded artwork tier is memory-only, so its erase behaviour is asserted here through the
/// store itself and through `LocalDataEraser`, the one sequence that has to drop it.
@MainActor
struct VehicleArtworkStoreTests {

    @Test
    func forgetDropsOnlyTheNamedVehicle() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let dropped = VehicleArtworkStore.source(vin: "artwork-drop", angle: 0)
        let kept = VehicleArtworkStore.source(vin: "ARTWORK-KEEP", angle: 0)
        _ = await store.artwork(source: dropped, data: png, pixelBudget: 512)
        _ = await store.artwork(source: kept, data: png, pixelBudget: 512)
        #expect(store.cached(source: dropped, data: png, pixelBudget: 512) != nil)

        // Matching is normalized, like the key producer: padding and case must not let an
        // erased vehicle's renders survive under a differently spelled VIN.
        store.forget(vin: " artwork-drop ")

        #expect(store.cached(source: dropped, data: png, pixelBudget: 512) == nil)
        #expect(store.cached(source: kept, data: png, pixelBudget: 512) != nil)

        // Forgetting is not a permanent ban: the same vehicle loaded again afterwards decodes.
        let reloaded = await store.artwork(source: dropped, data: png, pixelBudget: 512)
        #expect(reloaded != nil)
    }

    @Test
    func forgetAllDropsEveryVehicle() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let first = VehicleArtworkStore.source(vin: "ARTWORK-ALL-ONE", angle: 0)
        let second = VehicleArtworkStore.source(vin: "ARTWORK-ALL-TWO", angle: 1)
        _ = await store.artwork(source: first, data: png, pixelBudget: 512)
        _ = await store.artwork(source: second, data: png, pixelBudget: 512)

        store.forgetAll()

        #expect(store.cached(source: first, data: png, pixelBudget: 512) == nil)
        #expect(store.cached(source: second, data: png, pixelBudget: 512) == nil)
    }

    @Test
    func aDecodeForgottenWhilePendingAnswersNilAndDoesNotResurrect() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 2000, height: 1125)
        let source = VehicleArtworkStore.source(vin: "ARTWORK-PENDING", angle: 0)

        // `load` registers its waiter synchronously, so forgetting right after the call drops
        // the entry the decode will land on. The waiter must be answered (nil), not left hanging.
        let result: VehicleArtworkStore.Artwork? = await withCheckedContinuation { continuation in
            store.load(source: source, data: png, pixelBudget: 512) { continuation.resume(returning: $0) }
            store.forget(vin: "ARTWORK-PENDING")
        }
        #expect(result == nil)

        // The decode itself still finishes on its queue; when it lands it must not reinsert.
        for _ in 0..<20 {
            try await Task.sleep(nanoseconds: 25_000_000)
            #expect(store.cached(source: source, data: png, pixelBudget: 512) == nil)
        }
    }

    @Test
    func reloadWhileForgottenDecodeIsPending() async {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let source = VehicleArtworkStore.source(vin: "RELOAD", angle: 0)
        var cancelled = 0
        let fresh: VehicleArtworkStore.Artwork? = await withCheckedContinuation { continuation in
            store.load(source: source, data: png, pixelBudget: 512) { result in
                #expect(result == nil)
                cancelled += 1
            }
            store.forget(vin: "RELOAD")
            store.load(source: source, data: png, pixelBudget: 512) { continuation.resume(returning: $0) }
        }
        #expect(cancelled == 1)
        #expect(fresh != nil)
        #expect(store.cached(source: source, data: png, pixelBudget: 512) != nil)
    }

    @Test
    func aSessionEraseDropsTheArtworkOfThatVehicleOnly() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let dropped = VehicleArtworkStore.source(vin: "ERASER-ARTWORK-DROP", angle: 0)
        let kept = VehicleArtworkStore.source(vin: "ERASER-ARTWORK-KEEP", angle: 0)
        _ = await store.artwork(source: dropped, data: png, pixelBudget: 512)
        _ = await store.artwork(source: kept, data: png, pixelBudget: 512)

        let (eraser, _) = try makeEraser(artworkStore: store)
        try eraser.perform(.session(.vehicle("ERASER-ARTWORK-DROP")))

        #expect(store.cached(source: dropped, data: png, pixelBudget: 512) == nil)
        #expect(store.cached(source: kept, data: png, pixelBudget: 512) != nil)
    }

    @Test
    func aDetachKeepsTheArtworkForBringBack() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let source = VehicleArtworkStore.source(vin: "ERASER-ARTWORK-DETACH", angle: 0)
        _ = await store.artwork(source: source, data: png, pixelBudget: 512)

        let (eraser, _) = try makeEraser(artworkStore: store)
        try eraser.perform(.detach(.vehicle("ERASER-ARTWORK-DETACH")))

        #expect(store.cached(source: source, data: png, pixelBudget: 512) != nil)
    }

    @Test
    func aFleetWideEraseDropsEveryVehiclesArtwork() async throws {
        let store = VehicleArtworkStore()
        let png = Self.pngData(width: 400, height: 225)
        let first = VehicleArtworkStore.source(vin: "ERASER-ARTWORK-ALL-ONE", angle: 0)
        let second = VehicleArtworkStore.source(vin: "ERASER-ARTWORK-ALL-TWO", angle: 0)
        _ = await store.artwork(source: first, data: png, pixelBudget: 512)
        _ = await store.artwork(source: second, data: png, pixelBudget: 512)

        let (eraser, _) = try makeEraser(artworkStore: store)
        try eraser.perform(.everything(.all))

        #expect(store.cached(source: first, data: png, pixelBudget: 512) == nil)
        #expect(store.cached(source: second, data: png, pixelBudget: 512) == nil)
    }

    private func makeEraser(artworkStore: VehicleArtworkStore) throws -> (LocalDataEraser, ScopedPreferences) {
        let scoped = ScopedPreferences(label: "artwork-eraser")
        let database = try VehicleDatabase(database: .inMemory())
        let eraser = LocalDataEraser(
            database: database, preferences: scoped.store, imageCache: CarImageCache(),
            artworkStore: artworkStore, memoryCaches: VehicleMemoryCacheRegistry())
        return (eraser, scoped)
    }

    private static func solidImage(width: Int, height: Int) -> CGImage? {
        guard CGColorSpace(name: CGColorSpace.sRGB) != nil else { return nil }
        guard let context = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { return nil }
        context.setFillColor(red: 0.2, green: 0.2, blue: 0.25, alpha: 1.0)
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        return context.makeImage()
    }

    private static func pngData(width: Int, height: Int) -> Data {
        guard let image = solidImage(width: width, height: height) else { return Data() }
        let data = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(data as CFMutableData, "public.png" as CFString, 1, nil) else {
            return Data()
        }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else {
            return Data()
        }
        return data as Data
    }
}
