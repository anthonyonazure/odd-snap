import AppKit
import ScreenCaptureKit

/// Scrolling capture: scrolls the chosen area with posted scroll events and takes a frame after
/// each step, until the content stops moving, Esc is pressed or --max-frames is reached. The pointer
/// waits in the area's right-edge strip (where scroll bars live, and which the joining step ignores)
/// and goes back where it was afterwards. OddSnap joins the frames into one tall image.
/// Posting scroll events needs the Accessibility switch for OddSnap.
enum ScrollCommand {
    static func run(_ options: Options) -> Never {
        guard let x = options.double("x"), let y = options.double("y"),
              let w = options.double("width"), let h = options.double("height"), w >= 20, h >= 20 else {
            Output.fail("missing or too small --x --y --width --height")
        }
        let dir = options.required("out-dir")
        guard CGPreflightPostEventAccess() else {
            _ = CGRequestPostEventAccess()
            Output.fail("accessibility")
        }
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        let session = ScrollSession(area: CGRect(x: x, y: y, width: w, height: h), dir: dir,
                                    maxFrames: max(2, min(200, options.int("max-frames") ?? 60)),
                                    settle: (options.double("settle-ms") ?? 300) / 1000)
        Task { await session.run() }
        app.run()
        exit(0)
    }
}

final class ScrollSession: @unchecked Sendable {
    let area: CGRect
    let dir: String
    let maxFrames: Int
    let settle: Double
    var stopRequested = false
    var hud: NSPanel?

    init(area: CGRect, dir: String, maxFrames: Int, settle: Double) {
        self.area = area
        self.dir = dir
        self.maxFrames = maxFrames
        self.settle = settle
    }

    func run() async {
        do {
            try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
            let content = try await SCK.content()
            let displays = SCK.displays(content)
            guard let info = displays.first(where: { $0.frame.contains(CGPoint(x: area.midX, y: area.midY)) }) else {
                Output.fail("The area is off screen.")
            }
            let local = area.offsetBy(dx: -info.frame.minX, dy: -info.frame.minY)
            await MainActor.run { showHud(on: info) }
            Lifeline.onStop { [weak self] _ in self?.stopRequested = true }

            let original = CGEvent(source: nil)?.location ?? .zero
            let park = CGPoint(x: area.maxX - 6, y: area.midY)
            CGWarpMouseCursorPosition(park)
            // Natural scrolling turns posted wheel events around, so match the person's setting.
            let natural = UserDefaults.standard.object(forKey: "com.apple.swipescrolldirection") as? Bool ?? true
            let sign: Int32 = natural ? 1 : -1
            let step = Int32(max(20, area.height * 0.18))

            var frames: [String] = []
            var previous: [UInt8]?
            var still = 0
            var stoppedBy = "max-frames"
            for index in 0..<maxFrames {
                if stopRequested { stoppedBy = "stopped"; break }
                let image = try await SCK.region(info, local, content)
                let print = fingerprint(image)
                if let previous, difference(previous, print) < 0.6 {
                    still += 1
                    if still >= 2 { stoppedBy = "end"; break }
                } else {
                    still = 0
                    let path = (dir as NSString).appendingPathComponent(String(format: "frame-%03d.png", index))
                    guard writePNG(image, to: path, scale: info.scale) else { Output.fail("Could not write a frame.") }
                    frames.append(path)
                    Output.progress(["event": "frame", "count": frames.count])
                }
                previous = print
                // A few small steps scroll more reliably than one big one.
                for _ in 0..<4 {
                    if let event = CGEvent(scrollWheelEvent2Source: nil, units: .pixel, wheelCount: 1, wheel1: -step * sign, wheel2: 0, wheel3: 0) {
                        event.location = park
                        event.post(tap: .cghidEventTap)
                    }
                    try await Task.sleep(nanoseconds: 25_000_000)
                }
                try await Task.sleep(nanoseconds: UInt64(settle * 1_000_000_000))
            }
            CGWarpMouseCursorPosition(original)
            Output.success(["frames": frames, "scale": info.scale, "stoppedBy": stoppedBy,
                            "x": area.minX, "y": area.minY, "width": area.width, "height": area.height])
        } catch {
            Output.fail("Scrolling capture failed: \(error.localizedDescription)")
        }
    }

    /// A tiny grey thumbnail used only to tell whether the view still moves.
    func fingerprint(_ image: CGImage) -> [UInt8] {
        let w = 64, h = max(8, Int(64.0 * Double(image.height) / Double(max(1, image.width))))
        var data = [UInt8](repeating: 0, count: w * h)
        guard let ctx = CGContext(data: &data, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w,
                                  space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return data }
        ctx.interpolationQuality = .medium
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        return data
    }

    func difference(_ a: [UInt8], _ b: [UInt8]) -> Double {
        guard a.count == b.count, !a.isEmpty else { return 255 }
        var total = 0
        for i in 0..<a.count { total += abs(Int(a[i]) - Int(b[i])) }
        return Double(total) / Double(a.count)
    }

    @MainActor func showHud(on info: DisplayInfo) {
        guard let screen = NSScreen.screens.first(where: {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value == info.id
        }) else { return }
        let size = NSSize(width: 340, height: 40)
        let frame = NSRect(x: screen.frame.midX - size.width / 2, y: screen.frame.maxY - 90, width: size.width, height: size.height)
        let panel = HudPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .statusBar
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        let label = NSTextField(labelWithString: "Scrolling capture: press Esc to stop")
        label.textColor = .white
        label.font = .systemFont(ofSize: 13, weight: .medium)
        label.alignment = .center
        let box = NSView(frame: NSRect(origin: .zero, size: size))
        box.wantsLayer = true
        box.layer?.backgroundColor = NSColor.black.withAlphaComponent(0.75).cgColor
        box.layer?.cornerRadius = 20
        label.frame = NSRect(x: 0, y: 11, width: size.width, height: 18)
        box.addSubview(label)
        panel.contentView = box
        panel.onEscape = { [weak self] in self?.stopRequested = true }
        panel.orderFrontRegardless()
        panel.makeKey()
        hud = panel
    }
}

final class HudPanel: NSPanel {
    var onEscape: (() -> Void)?
    override var canBecomeKey: Bool { true }
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { onEscape?() } else { super.keyDown(with: event) }
    }
}
