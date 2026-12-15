import AppKit
import ScreenCaptureKit

/// Scrolling capture: scrolls the chosen area with posted scroll events and takes a frame after
/// each step, measuring how far each step really moved the page (ScrollJudge.swift), until no way of
/// scrolling moves it any further, Esc is pressed or --max-frames frames are kept. The pointer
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
            // The pointer first waits in the area's right-edge strip, where scroll bars live and which
            // joining ignores. In web apps whose content scrolls in a panel set in from the window's edge
            // (signed-in Upwork on the MacBook Pro), that strip is beside the panel and scrolling there
            // moves only the page around it, by a few points. So when little moves, it tries the middle.
            let parks = [CGPoint(x: area.maxX - 6, y: area.midY), CGPoint(x: area.midX, y: area.midY)]
            var parkIndex = 0
            var park = parks[0]
            CGWarpMouseCursorPosition(park)
            // macOS applies natural scrolling to the trackpad and mouse themselves, not to scroll events an
            // app posts: on the test Air with it off, steps flipped for it all went up. So steps always
            // ask for down; one that goes the wrong way (a tool turning it around) turns that way around.
            // The setting is only noted in the record.
            let natural = UserDefaults.standard.object(forKey: "com.apple.swipescrolldirection") as? Bool ?? true
            let sign: Int32 = 1
            // Each step should move the content about 70% of the area, so frames overlap for joining.
            let target = max(30, area.height * 0.72)
            // Apps scale posted scrolling differently (Safari and Edge move exactly what is sent, a Finder
            // list about twice that) and tools can speed it up. So each way of scrolling starts with a
            // short probe step, and from what it moved, later steps are sized to move about the target.
            var gains: [ScrollPlan.Kind: Double] = [:]
            var probed: Set<ScrollPlan.Kind> = []
            // Ways turned around that have clearly moved the page down; until then their changes are doubtful.
            var trustedTurned: Set<ScrollPlan.Kind> = []
            func planned(_ kind: ScrollPlan.Kind) -> Double {
                guard probed.contains(kind) else { return max(30, area.height * 0.3) }
                // Never more than the usual step: an app that moved less than sent (or a short move
                // misread as one) must not make the next step jump past the overlap.
                return min(target, max(20, target / (gains[kind] ?? 1)))
            }
            let tools = ScrollTools.rewriters()

            // For checks only: ODDSNAP_SCROLL_FIRST=gesture (or lines) starts with that way of scrolling.
            let first = ProcessInfo.processInfo.environment["ODDSNAP_SCROLL_FIRST"].flatMap(ScrollPlan.Kind.init(rawValue:))
            var plan = ScrollPlan(first: first ?? .precise)
            var frames: [String] = []
            var steps: [[String: Any]] = []
            var stoppedBy = "max-frames"
            var stopDetail = ""

            var image = try await SCK.region(info, local, content)
            var previous = fingerprint(image)
            var kept = ScrollThumb(image, scale: info.scale)
            var nudgeKept = false
            // For each kept frame, how far it should sit below the one before, in pixels, for joining.
            var shifts: [Any] = []
            // Every step since the last kept frame moved nothing, so the page moved only by the last one.
            var stillSinceKept = true
            // How far the kept frames have taken the page, in points, as measured: a frame kept as a
            // misread small move still counts only its measured points here, so a page that moved by a
            // few points of slack (the pointer beside the panel that scrolls) is not taken for progress.
            var progress = 0.0
            func keep(_ image: CGImage, expect: Int?) throws {
                let path = (dir as NSString).appendingPathComponent(String(format: "frame-%03d.png", frames.count))
                guard writePNG(image, to: path, scale: info.scale) else { throw ScrollError.frame }
                frames.append(path)
                shifts.append(expect.map { $0 as Any } ?? NSNull())
                Output.progress(["event": "frame", "count": frames.count])
            }
            try keep(image, expect: nil)

            // Steps that move nothing are tried other ways, so allow a few more steps than frames.
            for number in 1...(maxFrames * 2 + 8) {
                if stopRequested { stoppedBy = "stopped"; break }
                if frames.count >= maxFrames { stoppedBy = "max-frames"; break }
                let kind = plan.kind
                let down = plan.forward
                let distance = planned(kind)
                let sent = kind == .precise ? Self.preciseTotal(distance) : distance
                let expected = sent * (gains[kind] ?? 1)
                try await scroll(kind, distance: distance, sign: down ? sign : -sign, at: park)
                try await Task.sleep(nanoseconds: UInt64(settle * 1_000_000_000))
                // Apps take a step in their own time: Edge sometimes moves a burst of small pieces late,
                // Chrome animates, and a page past its end springs back. The frame is the view once it
                // has stopped changing (two looks alike), or after about 1.2 seconds more.
                image = try await SCK.region(info, local, content)
                var print = fingerprint(image)
                for _ in 0..<10 {
                    try await Task.sleep(nanoseconds: 120_000_000)
                    let later = try await SCK.region(info, local, content)
                    let laterPrint = fingerprint(later)
                    let still = difference(print, laterPrint) < 0.6
                    image = later
                    print = laterPrint
                    if still { break }
                }
                let unchanged = difference(previous, print) < 0.6
                previous = print
                let thumb = ScrollThumb(image, scale: info.scale)
                // For checks only: ODDSNAP_SCROLL_EVERY_STEP=1 also writes the view after every step.
                if ProcessInfo.processInfo.environment["ODDSNAP_SCROLL_EVERY_STEP"] == "1" {
                    _ = writePNG(image, to: (dir as NSString).appendingPathComponent(String(format: "step-%03d.png", number)), scale: info.scale)
                }
                let movement = unchanged ? ScrollMovement(points: 0, sure: true) : ScrollMovement.measure(from: kept, to: thumb)
                let result = ScrollStepResult.judge(unchanged: unchanged, movement: movement, asked: expected,
                                                    trusted: down || trustedTurned.contains(kind), exact: kind == .precise)
                if !down, result == .moved { trustedTurned.insert(kind) }
                // A clear, full move, either way, says how far this way of scrolling moves the page per point
                // sent. The short last step of a page says nothing about that.
                if movement.sure, result == .moved || result == .backwards, abs(movement.points) >= expected * 0.5 {
                    gains[kind] = min(4, max(0.25, abs(movement.points) / sent))
                }
                probed.insert(kind)
                var step: [String: Any] = ["n": number, "kind": kind.rawValue, "down": down, "asked": Int(sent.rounded()),
                                           "result": result.rawValue]
                if movement.sure { step["moved"] = Int(movement.points.rounded()) }
                steps.append(step)
                Output.progress(["event": "step"].merging(step) { a, _ in a })

                // A page that moved down only a little and stayed may have reached its last rows, so
                // that frame is kept once; the bounce that follows past the end adds nothing.
                if result.madeProgress || (result == .nudged && !nudgeKept) {
                    // The measured distance when sure; for a plain step that could not be measured (pages
                    // of look-alike rows), the distance it was expected to move: plain steps move by the
                    // same amount every time.
                    let expect: Int? = movement.sure && result != .unclear
                        ? Int((movement.points * info.scale).rounded())
                        : kind == .precise && stillSinceKept ? Int((expected * info.scale).rounded()) : nil
                    try keep(image, expect: expect)
                    progress += movement.sure ? movement.points : expected
                    kept = thumb
                    nudgeKept = result == .nudged
                    stillSinceKept = true
                } else if result != .ignored {
                    stillSinceKept = false
                }
                if !plan.record(result) {
                    // Less than a fifth of the area in all: the pointer may sit beside the part that
                    // scrolls. Start again from the view as it is, with the pointer in the middle.
                    if progress < area.height * 0.2, parkIndex + 1 < parks.count, !stopRequested {
                        parkIndex += 1
                        park = parks[parkIndex]
                        CGWarpMouseCursorPosition(park)
                        steps.append(["n": number, "kind": "pointer", "down": true, "asked": 0, "result": "moved-pointer"])
                        for path in frames { try? FileManager.default.removeItem(atPath: path) }
                        frames.removeAll()
                        shifts.removeAll()
                        plan = ScrollPlan(first: first ?? .precise)
                        gains.removeAll()
                        probed.removeAll()
                        trustedTurned.removeAll()
                        progress = 0
                        nudgeKept = false
                        stillSinceKept = true
                        try await Task.sleep(nanoseconds: 200_000_000)
                        image = try await SCK.region(info, local, content)
                        previous = fingerprint(image)
                        kept = ScrollThumb(image, scale: info.scale)
                        try keep(image, expect: nil)
                        continue
                    }
                    stoppedBy = frames.count > 1 ? "end" : "no-movement"
                    stopDetail = plan.stopReason
                    break
                }
                if number == maxFrames * 2 + 8 { stoppedBy = "step-limit" }
            }
            CGWarpMouseCursorPosition(original)
            Output.success(["frames": frames, "scale": info.scale, "stoppedBy": stoppedBy, "stopDetail": stopDetail,
                            "style": plan.kind.rawValue, "moved": frames.count > 1, "steps": steps, "tools": tools, "shifts": shifts,
                            "natural": natural,
                            "x": area.minX, "y": area.minY, "width": area.width, "height": area.height])
        } catch {
            Output.fail("Scrolling capture failed: \(error.localizedDescription)")
        }
    }

    /// One step down of about `distance` points, posted at the parked pointer the way `kind` says.
    /// Every kind keeps each event small: Apple notes large values can surprise apps.
    func scroll(_ kind: ScrollPlan.Kind, distance: Double, sign: Int32, at park: CGPoint) async throws {
        switch kind {
        case .precise:
            // Pixel steps of at most 25 points, as a trackpad sends without a gesture. Larger, quicker
            // pieces (even 46 points) made a Finder list scroll about twice as far: it speeds up fast scrolling.
            let (count, each) = Self.preciseSteps(distance)
            for _ in 0..<count {
                post(.pixel, -each * sign, phase: nil, at: park, past: true)
                try await Task.sleep(nanoseconds: 12_000_000)
            }
        case .gesture:
            // A trackpad swipe: began, four or more changed steps of at most 200 points (a fast
            // swipe on a real trackpad sends steps that size), ended. Edge acts on only part of a
            // long run of small steps, so a few larger ones scroll it the whole way.
            let count = max(4, Int((distance / 200).rounded(.up)))
            let each = Int32((distance / Double(count)).rounded())
            post(.pixel, 0, phase: ScrollPhase.began, at: park)
            for _ in 0..<count {
                try await Task.sleep(nanoseconds: 16_000_000)
                post(.pixel, -each * sign, phase: ScrollPhase.changed, at: park)
            }
            try await Task.sleep(nanoseconds: 16_000_000)
            post(.pixel, 0, phase: ScrollPhase.ended, at: park)
        case .lines:
            // A mouse wheel: notches of three lines; apps turn a line into roughly 10 to 40 points.
            let notches = max(1, Int((distance / 100).rounded()))
            for _ in 0..<notches {
                post(.line, -3 * sign, phase: nil, at: park, past: true)
                try await Task.sleep(nanoseconds: 30_000_000)
            }
        }
    }

    /// A plain step of `distance` points as equal pieces of at most 25 points.
    static func preciseSteps(_ distance: Double) -> (count: Int, each: Int32) {
        let count = max(4, Int((distance / 25).rounded(.up)))
        return (count, Int32((distance / Double(count)).rounded()))
    }

    /// The distance a plain step really sends, after rounding its pieces.
    static func preciseTotal(_ distance: Double) -> Double {
        let (count, each) = preciseSteps(distance)
        return Double(count) * Double(each)
    }

    /// Posts one scroll event at `point`. Trackpad swipes go in where the hardware's would, which mouse
    /// tools leave alone. Steps without a gesture phase look like a mouse wheel, which such tools turn,
    /// smooth or speed up; with `past` they go in after the hardware stage, where tools watching the
    /// hardware (macArmyKnife among them) treat them as already handled, as they do a remote screen's.
    func post(_ units: CGScrollEventUnit, _ delta: Int32, phase: Int64?, at point: CGPoint, past: Bool = false) {
        guard let event = CGEvent(scrollWheelEvent2Source: nil, units: units, wheelCount: 1, wheel1: delta, wheel2: 0, wheel3: 0) else { return }
        // A held key (Control zooms, Shift scrolls sideways) must not change what a step does.
        // Only the modifier keys are cleared: the flag that keeps macOS from merging quick steps
        // stays (without it Edge scrolled about a third as far and never settled at the end).
        event.flags.subtract([.maskShift, .maskControl, .maskAlternate, .maskCommand, .maskAlphaShift, .maskSecondaryFn])
        event.location = point
        if let phase { event.setIntegerValueField(ScrollPhase.field, value: phase) }
        // For checks only: ODDSNAP_SCROLL_AT_HARDWARE=1 posts every kind where the hardware's go, as before.
        let atHardware = ProcessInfo.processInfo.environment["ODDSNAP_SCROLL_AT_HARDWARE"] == "1"
        event.post(tap: past && !atHardware ? .cgSessionEventTap : .cghidEventTap)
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

/// kCGScrollWheelEventScrollPhase and its values (began, changed, ended), as a trackpad sets them.
enum ScrollPhase {
    static let field = CGEventField(rawValue: 99)!
    static let began: Int64 = 1
    static let changed: Int64 = 2
    static let ended: Int64 = 4
}

enum ScrollError: LocalizedError {
    case frame
    var errorDescription: String? { "Could not write a frame." }
}

enum ScrollTools {
    /// Other programs with an active event tap that can change or drop scroll events, by name, for the
    /// capture's record (the MacBook Pro has macArmyKnife, CapsFix and Wharf; the test Air none).
    static func rewriters() -> [String] {
        var count: UInt32 = 0
        guard CGGetEventTapList(0, nil, &count) == .success, count > 0 else { return [] }
        var taps = [CGEventTapInformation](repeating: CGEventTapInformation(), count: Int(count))
        guard CGGetEventTapList(count, &taps, &count) == .success else { return [] }
        let scrollBit: UInt64 = 1 << UInt64(CGEventType.scrollWheel.rawValue)
        let me = getpid()
        var names: [String] = []
        for tap in taps.prefix(Int(count)) where tap.enabled && tap.options == .defaultTap
            && (tap.eventsOfInterest & scrollBit) != 0 && pid_t(tap.tappingProcess) != me {
            let pid = pid_t(tap.tappingProcess)
            let name = NSRunningApplication(processIdentifier: pid)?.localizedName ?? "process \(pid)"
            if !names.contains(name) { names.append(name) }
        }
        return names
    }
}

final class HudPanel: NSPanel {
    var onEscape: (() -> Void)?
    override var canBecomeKey: Bool { true }
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 53 { onEscape?() } else { super.keyDown(with: event) }
    }
}
