import AppKit
import AVFoundation
import CoreGraphics
import ScreenCaptureKit
import VideoToolbox

/// One display, in global points with a top-left origin (the CoreGraphics convention), plus the
/// pixels per point ScreenCaptureKit reports for it.
struct DisplayInfo {
    let id: CGDirectDisplayID
    let frame: CGRect
    let scale: Double
    let display: SCDisplay

    var json: [String: Any] {
        ["id": Int(id), "x": frame.minX, "y": frame.minY, "width": frame.width, "height": frame.height,
         "scale": scale, "main": CGDisplayIsMain(id) != 0]
    }
}

enum SCK {
    static func content() async throws -> SCShareableContent {
        try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
    }

    /// OddSnap's own processes (this helper and the app that started it), left out of every capture.
    /// For pictures of OddSnap itself (its menus and cards), start OddSnap with
    /// ODDSNAP_CAPTURE_SELF=1 in its environment and they are included.
    static func ownApps(_ content: SCShareableContent) -> [SCRunningApplication] {
        if ProcessInfo.processInfo.environment["ODDSNAP_CAPTURE_SELF"] == "1" { return [] }
        let ownBundle = Bundle.main.bundleIdentifier
        let pids: Set<pid_t> = [getpid(), getppid()]
        return content.applications.filter { app in
            pids.contains(app.processID) || (ownBundle != nil && app.bundleIdentifier == ownBundle)
        }
    }

    static func displayFilter(_ display: SCDisplay, _ content: SCShareableContent) -> SCContentFilter {
        SCContentFilter(display: display, excludingApplications: ownApps(content), exceptingWindows: [])
    }

    static func displays(_ content: SCShareableContent) -> [DisplayInfo] {
        content.displays.map { display in
            let filter = displayFilter(display, content)
            let scale = Double(SCShareableContent.info(for: filter).pointPixelScale)
            return DisplayInfo(id: display.displayID, frame: CGDisplayBounds(display.displayID), scale: max(1, scale), display: display)
        }
    }

    /// The whole display, frozen, at its native pixels.
    static func snapshot(_ info: DisplayInfo, _ content: SCShareableContent, showCursor: Bool = false) async throws -> CGImage {
        let config = SCStreamConfiguration()
        config.width = Int((info.frame.width * info.scale).rounded())
        config.height = Int((info.frame.height * info.scale).rounded())
        config.captureResolution = .best
        config.showsCursor = showCursor
        return try await SCScreenshotManager.captureImage(contentFilter: displayFilter(info.display, content), configuration: config)
    }

    /// A rectangle of a display, captured fresh. `rect` is in display-local points.
    static func region(_ info: DisplayInfo, _ rect: CGRect, _ content: SCShareableContent) async throws -> CGImage {
        let config = SCStreamConfiguration()
        config.sourceRect = rect
        config.width = max(1, Int((rect.width * info.scale).rounded()))
        config.height = max(1, Int((rect.height * info.scale).rounded()))
        config.captureResolution = .best
        config.showsCursor = false
        return try await SCScreenshotManager.captureImage(contentFilter: displayFilter(info.display, content), configuration: config)
    }

    /// One window on its own, even when other windows cover it.
    static func window(_ window: SCWindow, shadow: Bool) async throws -> (CGImage, Double) {
        let filter = SCContentFilter(desktopIndependentWindow: window)
        let scale = max(1, Double(SCShareableContent.info(for: filter).pointPixelScale))
        let config = SCStreamConfiguration()
        config.width = max(1, Int((window.frame.width * scale).rounded()))
        config.height = max(1, Int((window.frame.height * scale).rounded()))
        config.captureResolution = .best
        config.showsCursor = false
        config.ignoreShadowsSingleWindow = !shadow
        let image = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
        return (image, scale)
    }

    /// Normal application windows on screen, front to back, without OddSnap's own.
    static func pickableWindows(_ content: SCShareableContent) -> [SCWindow] {
        let own = Set(ownApps(content).map(\.processID))
        let byId = Dictionary(uniqueKeysWithValues: content.windows.map { ($0.windowID, $0) })
        var ordered: [SCWindow] = []
        if let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] {
            for entry in list {
                guard let number = entry[kCGWindowNumber as String] as? UInt32,
                      let window = byId[number] else { continue }
                ordered.append(window)
            }
        } else {
            ordered = content.windows
        }
        return ordered.filter { window in
            window.windowLayer == 0 && window.isOnScreen && window.frame.width >= 40 && window.frame.height >= 40
                && !(window.owningApplication.map { own.contains($0.processID) } ?? false)
        }
    }

    static func displayUnderPointer(_ displays: [DisplayInfo]) -> DisplayInfo? {
        let location = CGEvent(source: nil)?.location ?? .zero
        return displays.first { $0.frame.contains(location) } ?? displays.first { CGDisplayIsMain($0.id) != 0 } ?? displays.first
    }
}

enum CaptureCommands {
    static func listDisplays() -> Never {
        runAsync {
            do {
                let content = try await SCK.content()
                Output.success(["displays": SCK.displays(content).map(\.json)])
            } catch {
                Output.fail("Could not list displays: \(error.localizedDescription)")
            }
        }
    }

    /// The display under the pointer (or --display ID), without OddSnap's windows.
    static func captureDisplay(_ options: Options) -> Never {
        let out = options.required("out")
        runAsync {
            do {
                let content = try await SCK.content()
                let displays = SCK.displays(content)
                let target = options.int("display").flatMap { id in displays.first { $0.id == CGDirectDisplayID(id) } }
                    ?? SCK.displayUnderPointer(displays)
                guard let info = target else { Output.fail("No display found.") }
                let image = try await SCK.snapshot(info, content, showCursor: options.flag("cursor"))
                guard writePNG(image, to: out, scale: info.scale) else { Output.fail("Could not write \(out).") }
                Output.success(["path": out, "width": image.width, "height": image.height, "scale": info.scale, "display": Int(info.id)])
            } catch {
                Output.fail("Screen capture failed: \(error.localizedDescription)")
            }
        }
    }
}

/// What this Mac allows and supports, for OddSnap to explain missing switches and hide features
/// the system lacks.
enum Probe {
    static func run() -> Never {
        var fields: [String: Any] = [
            "screenRecording": CGPreflightScreenCaptureAccess(),
            "accessibility": AXIsProcessTrusted(),
            "postEvents": CGPreflightPostEventAccess(),
            "microphone": microphoneStatus(),
            "macos": ProcessInfo.processInfo.operatingSystemVersionString,
        ]
        if #available(macOS 15.0, *) { fields["recordingOutput"] = true } else { fields["recordingOutput"] = false }
        if #available(macOS 26.0, *) {
            fields["translationSession"] = true
            fields["superResolution"] = VTSuperResolutionScalerConfiguration.isSupported
        } else {
            fields["translationSession"] = false
            fields["superResolution"] = false
        }
        Output.success(fields)
    }

    static func microphoneStatus() -> String {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: return "granted"
        case .denied: return "denied"
        case .restricted: return "restricted"
        case .notDetermined: return "notDetermined"
        @unknown default: return "unknown"
        }
    }
}
