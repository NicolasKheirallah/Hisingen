import AppKit
import ImageIO
import SwiftUI
import UniformTypeIdentifiers
@testable import HisingenDomain
@testable import HisingenSupport

extension InfoTabView {
    var hasVehiclePhotos: Bool {
        state.identity.imageData != nil || state.identity.interiorImageData != nil
            || !availableExteriorAngles.isEmpty || artwork.interior != nil
    }

    /// The plate beside the photo: never under privacy redaction, and not when the title already says it.
    static func heroPlate(_ registration: String?, beside title: String, redacted: Bool) -> String? {
        guard !redacted, let registration, !registration.isEmpty,
              title.range(of: registration, options: .caseInsensitive) == nil else { return nil }
        return registration
    }

    /// The model and year the title leaves out.
    static func heroSubtitle(modelName: String?, modelYear: String?, beside title: String) -> String? {
        func missing(_ value: String?) -> String? {
            guard let value, !value.isEmpty, title.range(of: value, options: .caseInsensitive) == nil else { return nil }
            return value
        }
        let parts = [missing(modelName), missing(modelYear).map { L10n.format("Model Year %@", $0) }].compactMap { $0 }
        return parts.isEmpty ? nil : parts.joined(separator: " · ")
    }

    // MARK: - Hero visual

    var heroVisualSection: some View {
        let isInterior = selectedAngleIndex == -1
        let currentImageData: Data? = {
            if isInterior {
                return state.identity.interiorImageData ?? artwork.interior
            }
            return artwork.exterior[selectedAngleIndex]
                 ?? (selectedAngleIndex == preferences.carRenderAngle.rawValue ? state.identity.imageData : nil)
        }()

        let exteriorAngles = availableExteriorAngles
        let supportsMultipleAngles = exteriorAngles.count > 1
        let hasInterior = (state.identity.interiorImageData != nil)
            || (artwork.interior != nil)
        let angleTitle = CarRenderAngle(rawValue: selectedAngleIndex)?.title ?? L10n.text("Exterior")

        return Card {
            VStack(spacing: 12) {
                // Angle & Interior View Switcher
                if supportsMultipleAngles || hasInterior {
                    ScrollViewReader { proxy in
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 5) {
                                if supportsMultipleAngles {
                                    ForEach(exteriorAngles, id: \.self) { angle in
                                        angleButton(title: angle.title, angle: angle.rawValue, icon: angle.symbol, proxy: proxy)
                                    }
                                } else {
                                    let exteriorAngle = exteriorAngles.first?.rawValue ?? preferences.carRenderAngle.rawValue
                                    angleButton(title: L10n.text("Exterior"), angle: exteriorAngle, icon: "car.side", proxy: proxy)
                                }
                                if hasInterior {
                                    angleButton(title: L10n.text("Interior"), angle: -1, icon: "carseat.left", proxy: proxy)
                                }
                            }
                            .padding(.horizontal, 2)
                            .padding(.vertical, 2)
                        }
                    }
                    .zIndex(10)
                }

                if let currentImageData {
                    ZStack {
                        RadialGradient(
                            colors: [Color.primary.opacity(0.06), Color.clear],
                            center: .center,
                            startRadius: 40,
                            endRadius: 170
                        )
                        .allowsHitTesting(false)

                        VehiclePresentationView(
                            identity: VehiclePresentationIdentity(vin: state.identity.vin, angle: selectedAngleIndex),
                            imageData: currentImageData
                        )
                        .frame(maxWidth: .infinity)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(.horizontal, -HisingenTheme.cardPadding)
                    .padding(.top, -4)
                    .clipped()
                    .contentShape(Rectangle())
                    .onTapGesture { openImageInPreview(currentImageData) }
                    // The click has no keyboard twin otherwise: the context menu is the only other
                    // way to the full-size image.
                    .focusable()
                    .onKeyPress(.return) {
                        openImageInPreview(currentImageData)
                        return .handled
                    }
                    .contextMenu {
                        Button {
                            copyImage(currentImageData)
                        } label: {
                            Label(L10n.text("Copy Image"), systemImage: "doc.on.doc")
                        }
                        Button {
                            saveImage(currentImageData)
                        } label: {
                            Label(L10n.text("Save Image…"), systemImage: "square.and.arrow.down")
                        }
                        Button {
                            openImageInPreview(currentImageData)
                        } label: {
                            Label(L10n.text("View Full Size"), systemImage: "arrow.up.left.and.arrow.down.right")
                        }
                    }
                    .accessibilityElement()
                    .accessibilityLabel(isInterior
                        ? L10n.text("Interior view of the vehicle")
                        : L10n.format("%@ studio render", angleTitle))
                    .accessibilityHint(L10n.text("Activate to open the full-size image"))
                    .accessibilityAddTraits(.isButton)
                } else {
                    ZStack {
                        RoundedRectangle(cornerRadius: 0)
                            .fill(Color.primary.opacity(0.04))
                            .frame(height: 120)
                        VStack(spacing: 6) {
                            HisSymbol(isInterior ? "carseat.left" : "car.side")
                                .hisSymbolSize(38)
                                .foregroundStyle(HisingenTheme.accent.opacity(0.7))
                            Text(isInterior ? L10n.text("Interior View") : L10n.text("Studio Render"))
                                .hisType(.label, weight: .medium)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .allowsHitTesting(false)
                }

                let primaryTitle = preferences.formattedVehicleTitle(
                    vin: state.identity.vin,
                    modelName: state.identity.modelName,
                    modelYear: state.identity.modelYear,
                    registrationNo: state.identity.registrationNo
                )
                let plate = Self.heroPlate(state.identity.registrationNo, beside: primaryTitle,
                                           redacted: preferences.privacyRedactionEnabled)
                let subtitleText = Self.heroSubtitle(modelName: state.identity.modelName,
                                                     modelYear: state.identity.modelYear, beside: primaryTitle)

                HStack(alignment: .center) {
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 6) {
                            Text(primaryTitle)
                                .hisType(.title, weight: .bold)
                                .foregroundStyle(HisingenTheme.ink)
                            if let color = state.identity.externalColour, !color.isEmpty && !isInterior {
                                Pill(
                                    text: color,
                                    color: HisingenTheme.accent,
                                    symbol: "paintpalette"
                                )
                            } else if isInterior, let upholstery = state.identity.upholstery, !upholstery.isEmpty {
                                Pill(
                                    text: upholstery,
                                    color: HisingenTheme.accent,
                                    symbol: "carseat.left"
                                )
                            }
                        }
                        if let subtitleText, !subtitleText.isEmpty {
                            Text(subtitleText)
                                .hisType(.label)
                                .foregroundStyle(HisingenTheme.inkMuted)
                        }
                    }
                    Spacer()
                    if let plate {
                        Text(plate)
                            .hisType(.body, weight: .bold, design: .monospaced)
                            .padding(.horizontal, 8)
                            .padding(.vertical, 3)
                            .background(Color.primary.opacity(0.06), in: RoundedRectangle(cornerRadius: 0))
                    }
                }
            }
        }
    }

    func angleButton(title: String, angle: Int, icon: String, proxy: ScrollViewProxy? = nil) -> some View {
        let isSelected = selectedAngleIndex == angle
        return Button {
            withAnimation(Motion.resolve(Motion.interaction)) {
                selectedAngleIndex = angle
                proxy?.scrollTo(angle, anchor: .center)
            }
            // Persist the exterior angle so re-opening the tab restores the last-viewed pose.
            if angle >= 0, let resolved = CarRenderAngle(rawValue: angle) {
                preferences.carRenderAngle = resolved
            }
        } label: {
            HStack(spacing: 4) {
                HisSymbol(icon)
                    .hisType(.micro)
                Text(title)
                    .hisType(.caption, weight: isSelected ? .bold : .medium)
            }
            .padding(.horizontal, 8)
            .padding(.vertical, 4)
            .background(isSelected ? HisingenTheme.accent.opacity(0.12) : Color.primary.opacity(0.05), in: RoundedRectangle(cornerRadius: 0))
            .foregroundStyle(isSelected ? HisingenTheme.accent : HisingenTheme.inkMuted)
            .contentShape(RoundedRectangle(cornerRadius: 0))
        }
        .buttonStyle(.pressable)
        .id(angle)
    }

    // MARK: - Hero image actions

    func copyImage(_ data: Data?) {
        guard let data else { return }
        Task {
            guard let png = await Task.detached(priority: .userInitiated, operation: {
                Self.pngData(from: data)
            }).value, let image = NSImage(data: png) else {
                imageError = L10n.text("The image could not be copied.")
                return
            }
            imageError = Self.copyFailure(image) { image in
                NSPasteboard.general.clearContents()
                return NSPasteboard.general.writeObjects([image])
            }
        }
    }

    /// Opens the render at full resolution in the system image viewer – reliable from inside a
    /// menu-bar popover, where an in-app sheet/overlay cannot size itself to the viewport.
    func openImageInPreview(_ data: Data?) {
        guard let data else { return }
        let displayName = state.model.displayName
        Task {
            guard let payload = await Task.detached(priority: .userInitiated, operation: {
                Self.pngData(from: data)
            }).value else {
                imageError = L10n.text("The image could not be prepared for opening.")
                return
            }
            imageError = await Self.previewFailure(payload, displayName: displayName) {
                NSWorkspace.shared.open($0)
            }
        }
    }

    static func copyFailure(_ image: NSImage, write: (NSImage) -> Bool) -> String? {
        write(image) ? nil : L10n.text("The image could not be copied.")
    }

    static func previewFailure(_ payload: Data, displayName: String, open: (URL) -> Bool) async -> String? {
        let name = "\(sanitizedFileStem(displayName))_\(UUID().uuidString).png"
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(name)
        do {
            try await Task.detached(priority: .utility) {
                try payload.write(to: url, options: .atomic)
            }.value
        } catch {
            return error.localizedDescription
        }
        guard open(url) else {
            try? FileManager.default.removeItem(at: url)
            return L10n.text("The image could not be opened.")
        }
        // Give the external viewer time to read the file after Launch Services accepts it.
        Task.detached(priority: .background) {
            try? await Task.sleep(for: .seconds(3600))
            try? FileManager.default.removeItem(at: url)
        }
        return nil
    }

    func saveImage(_ data: Data?) {
        guard let data else { return }
        let displayName = state.model.displayName
        Task {
            guard let png = await Task.detached(priority: .userInitiated, operation: {
                Self.pngData(from: data)
            }).value else {
                reportError = L10n.text("The image could not be prepared for saving.")
                return
            }
            let panel = NSSavePanel()
            panel.allowedContentTypes = [.png]
            panel.nameFieldStringValue = "\(Self.sanitizedFileStem(displayName))_render.png"
            panel.begin { response in
                guard response == .OK, let url = panel.url else { return }
                Task { @MainActor in
                    do {
                        try await Task.detached(priority: .utility) { try png.write(to: url, options: .atomic) }.value
                        NSHapticFeedbackManager.defaultPerformer.perform(.generic, performanceTime: .now)
                    } catch {
                        reportError = error.localizedDescription
                    }
                }
            }
        }
    }

    private static func sanitizedFileStem(_ displayName: String) -> String {
        let underscored = displayName.replacingOccurrences(of: " ", with: "_")
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "_-"))
        let sanitized = underscored.unicodeScalars.map { allowed.contains($0) ? String($0) : "_" }.joined()
        let trimmed = sanitized.trimmingCharacters(in: CharacterSet(charactersIn: "_"))
        return trimmed.isEmpty ? "vehicle" : String(trimmed.prefix(64))
    }

    private nonisolated static func pngData(from data: Data) -> Data? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        if CGImageSourceGetType(source) as String? == UTType.png.identifier { return data }
        guard let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let output = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(
            output, UTType.png.identifier as CFString, 1, nil
        ) else { return nil }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else { return nil }
        return output as Data
    }
}
