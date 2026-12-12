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
            var sign: Int32 = natural ? 1 : -1
            // Each step moves the content about 70% of the area, so frames overlap for joining.
            let distance = max(30, area.height * 0.72)

            // Apps and mouse tools take posted scrolling differently. A trackpad swipe goes first:
            // tools that turn mouse wheels around or speed them up leave the trackpad alone. Until
            // the content first moves, a step that changes nothing is retried as the next kind
            // (precise steps, then mouse wheel lines) before deciding the end is reached.
            var untried = Array(ScrollStyle.allCases.dropFirst())
            var style = ScrollStyle.allCases[0]
            var moved = false
            var flipped = false
            var frames: [String] = []
            var first: [UInt8]?
            var previous: [UInt8]?
            var still = 0
            var stoppedBy = "max-frames"
            for index in 0..<maxFrames {
                if stopRequested { stoppedBy = "stopped"; break }
                let image = try await SCK.region(info, local, content)
                let print = fingerprint(image)
                if let previous, difference(previous, print) < 0.6 {
                    if !moved, !untried.isEmpty {
                        style = untried.removeFirst()
                        Output.progress(["event": "style", "style": style.rawValue])
                    } else {
                        still += 1
                        if still >= 2 { stoppedBy = moved ? "end" : "no-movement"; break }
                    }
                } else if let previous, !moved, !flipped, let shift = verticalShift(from: previous, to: print), shift < 0 {
                    // The content went down: something between OddSnap and the app (a mouse tool
                    // that inverts scrolling) turned it around. Scroll the other way from now on,
                    // and keep this frame out of the picture.
                    sign = -sign
                    flipped = true
                    Output.progress(["event": "direction", "flipped": true])
                } else if let start = first, frames.count == 1, flipped, difference(start, print) < 0.6 {
                    // Back where it began after turning around: nothing new to keep yet.
                } else {
                    if previous != nil { moved = true }
                    if first == nil { first = print }
                    still = 0
                    let path = (dir as NSString).appendingPathComponent(String(format: "frame-%03d.png", index))
                    guard writePNG(image, to: path, scale: info.scale) else { Output.fail("Could not write a frame.") }
                    frames.append(path)
                    Output.progress(["event": "frame", "count": frames.count])
                }
                previous = print
                try await scroll(style, distance: distance, sign: sign, at: park)
                try await Task.sleep(nanoseconds: UInt64(settle * 1_000_000_000))
            }
            CGWarpMouseCursorPosition(original)
            Output.success(["frames": frames, "scale": info.scale, "stoppedBy": stoppedBy, "style": style.rawValue, "moved": moved, "flipped": flipped,
                            "x": area.minX, "y": area.minY, "width": area.width, "height": area.height])
        } catch {
            Output.fail("Scrolling capture failed: \(error.localizedDescription)")
        }
    }

    /// One step down of about `distance` points, posted at the parked pointer the way `style` says.
    /// Every kind keeps each event small: Apple notes large values can surprise apps.
    func scroll(_ style: ScrollStyle, distance: Double, sign: Int32, at park: CGPoint) async throws {
        switch style {
        case .precise:
            // Pixel steps of at most 100 points, as a trackpad sends without a gesture.
            let count = max(4, Int((distance / 100).rounded(.up)))
            let each = Int32((distance / Double(count)).rounded())
            for _ in 0..<count {
                post(.pixel, -each * sign, phase: nil, at: park)
                try await Task.sleep(nanoseconds: 16_000_000)
            }
        case .gesture:
            // A trackpad swipe: began, a run of changed steps of at most 60 points, ended.
            let count = max(4, Int((distance / 60).rounded(.up)))
            let each = Int32((distance / Double(count)).rounded())
            post(.pixel, 0, phase: ScrollStyle.phaseBegan, at: park)
            for _ in 0..<count {
                try await Task.sleep(nanoseconds: 16_000_000)
                post(.pixel, -each * sign, phase: ScrollStyle.phaseChanged, at: park)
            }
            try await Task.sleep(nanoseconds: 16_000_000)
            post(.pixel, 0, phase: ScrollStyle.phaseEnded, at: park)
        case .lines:
            // A mouse wheel: notches of three lines; apps turn a line into roughly 10 to 40 points.
            let notches = max(1, Int((distance / 100).rounded()))
            for _ in 0..<notches {
                post(.line, -3 * sign, phase: nil, at: park)
                try await Task.sleep(nanoseconds: 30_000_000)
            }
        }
    }

    func post(_ units: CGScrollEventUnit, _ delta: Int32, phase: Int64?, at point: CGPoint) {
        guard let event = CGEvent(scrollWheelEvent2Source: nil, units: units, wheelCount: 1, wheel1: delta, wheel2: 0, wheel3: 0) else { return }
        event.location = point
        if let phase { event.setIntegerValueField(ScrollStyle.phaseField, value: phase) }
        event.post(tap: .cghidEventTap)
    }

    /// How far, in thumbnail rows, the content moved between two thumbnails: positive when it went
    /// up (the view scrolled down, as wanted), negative when it went down. Nil when no shift
    /// explains the change clearly better than none.
    func verticalShift(from a: [UInt8], to b: [UInt8], width: Int = 64) -> Int? {
        let rows = a.count / width
        guard rows >= 8, a.count == b.count else { return nil }
        func cost(_ shift: Int) -> Double {
            var total = 0
            var count = 0
            for row in 0..<rows {
                let source = row + shift
                guard source >= 0, source < rows else { continue }
                for column in 0..<width { total += abs(Int(a[source * width + column]) - Int(b[row * width + column])) }
                count += width
            }
            return count < width * rows / 3 ? .infinity : Double(total) / Double(count)
        }
        let unmoved = cost(0)
        var best = (cost: Double.infinity, shift: 0)
        for shift in -(rows * 2 / 3)...(rows * 2 / 3) where shift != 0 {
            let value = cost(shift)
            if value < best.cost { best = (value, shift) }
        }
        return best.cost < unmoved * 0.7 ? best.shift : nil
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

/// The kinds of scrolling OddSnap can post, in the order it tries them.
enum ScrollStyle: String, CaseIterable {
    case gesture, precise, lines

    /// kCGScrollWheelEventScrollPhase and its values (began, changed, ended), as a trackpad sets them.
    static let phaseField = CGEventField(rawValue: 99)!
    static let phaseBegan: Int64 = 1
    static let phaseChanged: Int64 = 2
    static let phaseEnded: Int64 = 4
}

final class HudPanel: NSPanel {
    var onEscape: (() -> Void)?
    override var canBecomeKey: Bool { true }
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { onEscape?() } else { super.keyDown(with: event) }
    }
}
