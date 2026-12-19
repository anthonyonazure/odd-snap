import AppKit
import ScreenCaptureKit

/// OddSnap's selection overlay: every display is frozen first, then shown full screen so the person
/// picks an area, a window, a colour or a distance on a still picture. Modes:
///   area    drag a box; it captures the moment the mouse comes up, every time. Nothing after
///           the release (a move, a key, another click) can hold it back. With
///           --confirm-with-return (the "Press Enter to confirm a selection" setting) the box
///           stays instead, can be moved, and Return, Enter or a click on it captures it. That
///           setting is the only way a box ever waits for Return.
///   window  hover to highlight a window, click to capture it alone
///   picker  a magnifier follows the pointer; click copies the colour
///   ruler   drag to measure
///   select  like area, but only reports the box (for recording and scrolling capture). With
///           --pick-scroll (scrolling capture) a single click picks the part of the window under
///           it that scrolls, outlined while the pointer hovers, as well as a dragged box.
/// --script drives the same code path without a mouse (rect:x,y,w,h | window:x,y | point:x,y |
/// line:x1,y1,x2,y2 | click:x,y, in global points) so every mode can be checked automatically.
/// Several steps separated by spaces play a gesture in order (down:x,y drag:x,y up:x,y move:x,y
/// key:code wait:ms, or rect:...); if nothing finished soon after the last one, the helper fails
/// with code "waiting" and the hint the person would be reading.
/// --test-screen WxH runs the same selection logic on a blank pretend display, with no windows on
/// screen and no Screen Recording needed, so the tests can play gestures anywhere.
enum OverlayCommand {
    static func run(_ options: Options) -> Never {
        MainActor.assumeIsolated {
            let app = NSApplication.shared
            app.setActivationPolicy(.accessory)
            let controller = OverlayController(options: options)
            Task { await controller.load() }
            app.run()
        }
        exit(0)
    }
}

enum OverlayMode: String {
    case area, window, picker, ruler, select
}

/// A display as the selection screen needs it: where it is, its id and its pixel density.
struct OverlayScreen {
    let id: CGDirectDisplayID
    let frame: CGRect
    let scale: Double

    init(_ info: DisplayInfo) {
        id = info.id
        frame = info.frame
        scale = info.scale
    }

    init(id: CGDirectDisplayID, frame: CGRect, scale: Double) {
        self.id = id
        self.frame = frame
        self.scale = scale
    }
}

/// ScreenCaptureKit windows in production; geometry-only fixtures on a pretend test screen.
struct OverlayWindow {
    let native: SCWindow?
    let windowID: CGWindowID
    let frame: CGRect
    let title: String?
    var owningApplication: SCRunningApplication? { native?.owningApplication }

    init(_ window: SCWindow) {
        native = window; windowID = window.windowID; frame = window.frame; title = window.title
    }
    init(id: CGWindowID, frame: CGRect) {
        native = nil; windowID = id; self.frame = frame; title = "Sample \(id)"
    }
}

/// A full-screen panel that can take keys without making OddSnap the active app, so Esc and
/// Return never reach the app underneath.
final class OverlayPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}

@MainActor
final class OverlayController {
    let options: Options
    var mode: OverlayMode
    /// A dragged box waits for Return (or a click on it) instead of capturing on release.
    let confirmWithReturn: Bool
    /// --test-screen: a pretend display and no real mouse.
    let testScreen: Bool
    var displays: [(info: OverlayScreen, image: CGImage)] = []
    var windows: [OverlayWindow] = []
    var content: SCShareableContent?
    var panels: [OverlayPanel] = []
    var views: [OverlayView] = []

    // Selection state, in global points (top-left origin).
    var selection: CGRect?
    var dragStart: CGPoint?
    var moveOffset: CGPoint?
    var gestureChanged = false
    var pointer: CGPoint = .zero
    var hoveredWindow: OverlayWindow?
    var pressedWindow: CGWindowID?
    var windowArmed = true
    var inputReadyAt: TimeInterval = 0
    var finished = false
    var previousMode: OverlayMode = .area

    // Scrolling capture's click to pick.
    let pickScroll: Bool
    var scrollPick: ScrollPick?
    var lastPickPoint: CGPoint?
    var pickLookupPoint: CGPoint?   // a question to the other app is running for this point
    var pendingClick: CGPoint?      // a click waiting for that app's answer

    /// A box narrower or shorter than this (in points) is a stray click, not a selection.
    static let minimumSide: CGFloat = 4

    init(options: Options) {
        self.options = options
        self.mode = OverlayMode(rawValue: options.string("mode") ?? "area") ?? .area
        self.confirmWithReturn = options.flag("confirm-with-return")
        self.testScreen = options.string("test-screen") != nil
        self.pickScroll = options.flag("pick-scroll")
    }

    func load() async {
        if let size = options.string("test-screen") {
            loadTestScreen(size)
            return
        }
        do {
            let content = try await SCK.content()
            let infos = SCK.displays(content)
            var frozen: [(DisplayInfo, CGImage)] = []
            for info in infos {
                frozen.append((info, try await SCK.snapshot(info, content)))
            }
            self.content = content
            self.displays = frozen.map { (info: OverlayScreen($0.0), image: $0.1) }
            self.windows = SCK.pickableWindows(content).map(OverlayWindow.init)
            self.pointer = CGEvent(source: nil)?.location ?? .zero
            show()
            if let script = options.string("script") {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { self.runScript(script) }
            }
        } catch {
            Output.fail("Could not freeze the screen: \(error.localizedDescription)")
        }
    }

    /// --test-screen WxH: one blank pretend display at the origin and no windows. Nothing is shown,
    /// so the selection logic can be played by --script without touching anyone's screen.
    func loadTestScreen(_ size: String) {
        let parts = size.lowercased().split(separator: "x").compactMap { Double($0) }
        guard parts.count == 2, parts[0] >= 1, parts[1] >= 1 else { Output.fail("bad --test-screen, expected WxH") }
        let scale = max(1, options.double("test-scale") ?? 1)
        let width = Int(parts[0] * scale), height = Int(parts[1] * scale)
        guard let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let image = ctx.makeImage() else { Output.fail("Could not make the test screen.") }
        displays = [(info: OverlayScreen(id: 1, frame: CGRect(x: 0, y: 0, width: parts[0], height: parts[1]), scale: scale), image: image)]
        windowArmed = !options.flag("test-button-held")
        if options.flag("test-windows") {
            windows = [OverlayWindow(id: 1, frame: CGRect(x: 20, y: 20, width: 300, height: 300)),
                       OverlayWindow(id: 2, frame: CGRect(x: 400, y: 20, width: 300, height: 300))]
        }
        guard let script = options.string("script") else { Output.fail("--test-screen needs --script") }
        runScript(script)
    }

    // MARK: Windows

    func show() {
        for (index, entry) in displays.enumerated() {
            guard let screen = NSScreen.screens.first(where: { screenID($0) == entry.info.id }) else { continue }
            let panel = OverlayPanel(contentRect: screen.frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
            panel.level = .screenSaver
            panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle, .stationary]
            panel.isOpaque = true
            panel.hasShadow = false
            panel.acceptsMouseMovedEvents = true
            panel.title = "OddSnap selection"
            let view = OverlayView(frame: NSRect(origin: .zero, size: screen.frame.size), controller: self, displayIndex: index)
            panel.contentView = view
            panel.setFrame(screen.frame, display: true)
            panel.orderFrontRegardless()
            panels.append(panel)
            views.append(view)
        }
        inputReadyAt = ProcessInfo.processInfo.systemUptime
        windowArmed = NSEvent.pressedMouseButtons & 1 == 0
        // Key focus goes to the panel under the pointer.
        let under = displays.firstIndex { $0.info.frame.contains(pointer) } ?? 0
        if under < panels.count { panels[under].makeKey() }
        NSCursor.crosshair.set()
        updateHover()
        if pickScroll, mode == .select { updateScrollPick() }
        redraw()
    }

    func screenID(_ screen: NSScreen) -> CGDirectDisplayID? {
        (screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value
    }

    func redraw() { views.forEach { $0.needsDisplay = true } }

    func displayIndex(containing point: CGPoint) -> Int? {
        displays.firstIndex { $0.info.frame.contains(point) }
    }

    // MARK: Input, in global points

    func mouseDown(_ point: CGPoint) {
        pendingClick = nil
        pointer = point
        switch mode {
        case .window:
            // Never use the previous mouse-move event's target.
            updateHover()
            pressedWindow = windowArmed ? hoveredWindow?.windowID : nil
        case .picker:
            finishColor(at: point)
        case .area, .select, .ruler:
            // A box is only still there when it waits for Return; pressing inside it moves it.
            if mode != .ruler, let sel = selection, sel.contains(point) {
                moveOffset = CGPoint(x: point.x - sel.minX, y: point.y - sel.minY)
            } else {
                dragStart = point
                selection = nil
            }
            gestureChanged = false
        }
        redraw()
    }

    func mouseDragged(_ point: CGPoint) {
        pointer = point
        if let start = dragStart {
            selection = clampToDisplay(rect(from: start, to: point), anchor: start)
            gestureChanged = true
        } else if let offset = moveOffset, let sel = selection {
            let moved = CGRect(x: point.x - offset.x, y: point.y - offset.y, width: sel.width, height: sel.height)
            selection = clampToDisplay(moved, anchor: CGPoint(x: moved.midX, y: moved.midY))
            gestureChanged = true
        }
        redraw()
    }

    /// The button came up. A dragged box captures right here, unless Return must confirm it.
    /// `missed` is a release that never arrived as an event (see mouseMoved).
    func mouseUp(_ point: CGPoint, missed: Bool = false) {
        pointer = point
        if mode == .window {
            let pressed = pressedWindow
            pressedWindow = nil
            updateHover()
            if !windowArmed { windowArmed = true; redraw(); return }
            if let window = hoveredWindow, window.windowID == pressed {
                finishWindow(window, by: "click")
            }
            redraw()
            return
        }
        let changed = gestureChanged
        let pressedInsideBox = moveOffset != nil
        dragStart = nil
        moveOffset = nil
        gestureChanged = false
        if mode == .ruler {
            if let sel = selection { finishRuler(sel) }
            return
        }
        guard mode == .area || mode == .select else { return }
        if !changed {
            // A box waiting for Return: a click on it captures it too.
            if pressedInsideBox, let sel = selection {
                finishArea(sel, by: "click")
                return
            }
            // Scrolling capture: a single click picks the part of the window under it that scrolls.
            if pickScroll, mode == .select, windowUnder(point) != nil {
                pickScrollTarget(at: point)
                return
            }
        }
        guard let sel = selection else { redraw(); return }
        // A stray click or a sliver is not a selection. Drop it, so no box is ever left that only
        // Return could take; the next drag starts afresh.
        guard sel.width >= Self.minimumSide, sel.height >= Self.minimumSide else {
            selection = nil
            redraw()
            return
        }
        if confirmWithReturn {
            redraw()
            return
        }
        finishArea(sel, by: missed ? "missed-release" : "release")
    }

    func mouseMoved(_ point: CGPoint) {
        if !testScreen, NSEvent.pressedMouseButtons & 1 == 0 { windowArmed = true }
        // The pointer moves with no button down while a drag is still open: its mouse-up never
        // arrived (an app tapping input, or a focus change, can swallow one). Finish the drag where
        // it reached, as the release would have.
        if dragStart != nil || moveOffset != nil, testScreen || NSEvent.pressedMouseButtons & 1 == 0 {
            mouseUp(pointer, missed: true)
            if finished { return }
        }
        pointer = point
        if mode == .window { updateHover() }
        if pickScroll, mode == .select, selection == nil, dragStart == nil { updateScrollPick() }
        redraw()
    }

    func keyDown(_ keyCode: UInt16) {
        switch keyCode {
        case 53: // Esc
            Output.cancelled("escape")
        case 36, 76: // Return, Enter
            if mode == .window, windowArmed, let window = hoveredWindow { finishWindow(window, by: "return") }
            else if let sel = selection, sel.width >= 1, sel.height >= 1 {
                if mode == .ruler { finishRuler(sel) } else { finishArea(sel, by: "return") }
            } else if mode == .select, options.flag("allow-screen"), let index = displayIndex(containing: pointer) {
                finishScreen(displays[index].info)
            }
        case 49: // Space switches between area and window
            pressedWindow = nil
            if mode == .area || mode == .select { previousMode = mode; mode = .window; selection = nil; updateHover() }
            else if mode == .window { mode = previousMode; hoveredWindow = nil }
            redraw()
        default:
            break // other keys never hold back or change a selection
        }
    }

    /// The line along the top of the screen: what to do next.
    var hint: String {
        switch mode {
        case .area, .select:
            if pendingClick != nil { return "Finding the part that scrolls… · Esc to cancel" }
            if confirmWithReturn, selection != nil, dragStart == nil, moveOffset == nil {
                return "Press Return or click the box to capture · Drag it to move it · Esc to cancel"
            }
            let then = confirmWithReturn ? ", then press Return" : ""
            if mode == .select {
                return pickScroll ? "Click what to scroll, or drag an area\(then) · Esc to cancel"
                    : options.flag("allow-screen") ? "Drag an area\(then) · Space for a window · Return for the whole screen · Esc to cancel"
                    : "Drag to choose an area\(then) · Esc to cancel"
            }
            return confirmWithReturn ? "Drag an area, then press Return · Space for a window · Esc to cancel"
                                     : "Drag to capture · Space for a window · Esc to cancel"
        case .window: return "Click a window · Space for an area · Esc to cancel"
        case .picker: return "Click to copy a colour · Esc to cancel"
        case .ruler: return "Drag to measure · Esc to cancel"
        }
    }

    // MARK: Scrolling capture's click to pick
    //
    // Which part of a window scrolls comes from the other app's accessibility tree. An app can take
    // seconds to answer the first question (a web page builds its tree on demand), so it is asked
    // off the main thread: the overlay keeps drawing and Esc always works.

    /// The window under a point, front first.
    func windowUnder(_ point: CGPoint) -> OverlayWindow? { windows.first { $0.frame.contains(point) } }

    /// Starts finding the part that scrolls at a point, one question at a time; the answer comes
    /// back through applyScrollPick.
    func lookUpScrollPick(at point: CGPoint) {
        guard pickLookupPoint == nil, let window = windowUnder(point) else { return }
        let frame = window.frame
        let windowID = window.windowID
        let pid = window.owningApplication?.processID
        let name = [window.owningApplication?.applicationName, window.title].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
        let display = displayIndex(containing: point).map { displays[$0].info.frame }
        pickLookupPoint = point
        Task.detached(priority: .userInitiated) { [self] in
            let area = pid.flatMap { ScrollAreaFinder.area(pid: $0, at: point, window: frame) }
            await applyScrollPick(at: point, area: area, window: frame, windowID: windowID, name: name, display: display)
        }
    }

    /// The other app answered for `point`: the scroll area there, its window's main scroll area,
    /// or nothing (then the whole window), kept on the display under the point.
    func applyScrollPick(at point: CGPoint, area: CGRect?, window: CGRect, windowID: CGWindowID, name: String, display: CGRect?) {
        pickLookupPoint = nil
        guard !finished else { return }
        var rect = area ?? window
        if let display { rect = rect.intersection(display) }
        rect = rect.intersection(window)
        let pick = !rect.isNull && rect.width >= 20 && rect.height >= 20 ? ScrollPick(rect: rect, name: name, windowID: windowID) : nil
        scrollPick = pick
        lastPickPoint = point
        if let click = pendingClick {
            let clickWindow = windowUnder(click)?.windowID
            // The waiting click picks this when it is this answer's window, and the part holds the
            // click or the answer was for the click itself.
            if let pick, clickWindow == windowID, pick.rect.contains(click) || point == click {
                pendingClick = nil
                finishArea(pick.rect, by: "pick")
                return
            }
            if clickWindow == nil || point == click {
                pendingClick = nil
            } else {
                lookUpScrollPick(at: click)
                redraw()
                return
            }
        }
        redraw()
        // The pointer may have moved on while the app answered.
        if selection == nil, dragStart == nil { updateScrollPick() }
    }

    /// Keeps the hover outline current, asking the other app only when the pointer leaves the
    /// outlined part, and never twice about the same place.
    func updateScrollPick() {
        guard pendingClick == nil else { return }
        guard let windowID = windowUnder(pointer)?.windowID else {
            scrollPick = nil
            return
        }
        if let current = scrollPick, current.windowID == windowID, current.rect.contains(pointer) { return }
        if let last = lastPickPoint, scrollPick?.windowID == windowID, hypot(pointer.x - last.x, pointer.y - last.y) < 6 { return }
        lookUpScrollPick(at: pointer)
    }

    /// A single click in scrolling capture: picks at once when the outline already covers it, or as
    /// soon as the app has answered for the click's place.
    func pickScrollTarget(at point: CGPoint) {
        guard let window = windowUnder(point) else { return }
        if let pick = scrollPick, pick.windowID == window.windowID, pick.rect.contains(point) {
            finishArea(pick.rect, by: "pick")
            return
        }
        pendingClick = point
        lookUpScrollPick(at: point)
        redraw()
    }

    func updateHover() {
        guard mode == .window else { hoveredWindow = nil; return }
        hoveredWindow = windows.first { $0.frame.contains(pointer) }
    }

    func rect(from a: CGPoint, to b: CGPoint) -> CGRect {
        CGRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(b.x - a.x), height: abs(b.y - a.y))
    }

    /// A selection stays on the display it started on.
    func clampToDisplay(_ r: CGRect, anchor: CGPoint) -> CGRect {
        guard let index = displayIndex(containing: anchor) ?? displayIndex(containing: CGPoint(x: r.midX, y: r.midY)) else { return r }
        return r.intersection(displays[index].info.frame)
    }

    // MARK: Finishing

    func hidePanels() { panels.forEach { $0.orderOut(nil) } }

    func finishArea(_ sel: CGRect, by trigger: String) {
        guard !finished else { return }
        finished = true
        guard let index = displayIndex(containing: CGPoint(x: sel.midX, y: sel.midY)) else { Output.fail("The selection is off screen.") }
        let entry = displays[index]
        let local = sel.offsetBy(dx: -entry.info.frame.minX, dy: -entry.info.frame.minY)
        let scale = entry.info.scale
        var report: [String: Any] = [
            "kind": "area", "display": Int(entry.info.id), "scale": scale,
            "x": sel.minX, "y": sel.minY, "width": sel.width, "height": sel.height,
            "localX": local.minX, "localY": local.minY, "by": trigger,
        ]
        hidePanels()
        if mode == .select {
            Output.success(report)
        }
        let pixels = CGRect(x: (local.minX * scale).rounded(), y: (local.minY * scale).rounded(),
                            width: (local.width * scale).rounded(), height: (local.height * scale).rounded())
            .intersection(CGRect(x: 0, y: 0, width: entry.image.width, height: entry.image.height))
        guard let cropped = entry.image.cropping(to: pixels) else { Output.fail("Could not cut out the selection.") }
        let out = options.required("out")
        guard writePNG(cropped, to: out, scale: scale) else { Output.fail("Could not write \(out).") }
        report["path"] = out
        report["pixelWidth"] = cropped.width
        report["pixelHeight"] = cropped.height
        Output.success(report)
    }

    /// A whole display, reported for recording (Return with nothing selected).
    func finishScreen(_ info: OverlayScreen) {
        guard !finished else { return }
        finished = true
        hidePanels()
        Output.success(["kind": "display", "display": Int(info.id), "scale": info.scale,
                        "x": info.frame.minX, "y": info.frame.minY, "width": info.frame.width, "height": info.frame.height])
    }

    func finishWindow(_ window: OverlayWindow, by: String = "script") {
        guard !finished else { return }
        finished = true
        hidePanels()
        var report: [String: Any] = [
            "kind": "window", "windowId": Int(window.windowID), "by": by,
            "x": window.frame.minX, "y": window.frame.minY, "width": window.frame.width, "height": window.frame.height,
            "title": window.title ?? "", "app": window.owningApplication?.applicationName ?? "",
        ]
        if previousMode == .select || mode == .select || options.flag("report-only") { Output.success(report) }
        let out = options.required("out")
        let shadow = options.flag("shadow")
        Task {
            do {
                guard let native = window.native else { Output.fail("Test windows cannot capture a real screen.") }
                let (image, scale) = try await SCK.window(native, shadow: shadow)
                guard writePNG(image, to: out, scale: scale) else { Output.fail("Could not write \(out).") }
                report["path"] = out
                report["pixelWidth"] = image.width
                report["pixelHeight"] = image.height
                report["scale"] = scale
                Output.success(report)
            } catch {
                Output.fail("Window capture failed: \(error.localizedDescription)")
            }
        }
    }

    func finishColor(at point: CGPoint) {
        guard !finished, let (r, g, b) = color(at: point) else { return }
        finished = true
        hidePanels()
        Output.success(["kind": "color", "hex": String(format: "#%02X%02X%02X", r, g, b), "r": r, "g": g, "b": b,
                        "x": point.x, "y": point.y])
    }

    func finishRuler(_ sel: CGRect) {
        guard !finished, let start = rulerStart, let end = rulerEnd else { return }
        finished = true
        hidePanels()
        let scale = displayIndex(containing: start).map { displays[$0].info.scale } ?? 1
        let dx = end.x - start.x, dy = end.y - start.y
        Output.success(["kind": "ruler", "scale": scale,
                        "width": abs(dx), "height": abs(dy), "length": hypot(dx, dy),
                        "pixelWidth": (abs(dx) * scale).rounded(), "pixelHeight": (abs(dy) * scale).rounded(),
                        "pixelLength": (hypot(dx, dy) * scale).rounded(),
                        "x1": start.x, "y1": start.y, "x2": end.x, "y2": end.y])
    }

    // The ruler measures from where the drag began to where the pointer is.
    var rulerStart: CGPoint?
    var rulerEnd: CGPoint?

    /// The frozen pixel under a global point.
    func color(at point: CGPoint) -> (Int, Int, Int)? {
        guard let index = displayIndex(containing: point) else { return nil }
        let entry = displays[index]
        let x = Int(((point.x - entry.info.frame.minX) * entry.info.scale).rounded(.down))
        let y = Int(((point.y - entry.info.frame.minY) * entry.info.scale).rounded(.down))
        guard x >= 0, y >= 0, x < entry.image.width, y < entry.image.height,
              let pixel = entry.image.cropping(to: CGRect(x: x, y: y, width: 1, height: 1)) else { return nil }
        var data = [UInt8](repeating: 0, count: 4)
        guard let ctx = CGContext(data: &data, width: 1, height: 1, bitsPerComponent: 8, bytesPerRow: 4,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        ctx.draw(pixel, in: CGRect(x: 0, y: 0, width: 1, height: 1))
        return (Int(data[0]), Int(data[1]), Int(data[2]))
    }

    // MARK: Scripted selection

    func runScript(_ script: String) {
        let steps = script.split(separator: " ").map(String.init)
        guard steps.count > 1 else {
            runStep(script.trimmingCharacters(in: .whitespaces), alone: true)
            return
        }
        Task { @MainActor in
            for step in steps {
                if step.hasPrefix("wait:") {
                    let ms = Double(step.dropFirst(5)) ?? 0
                    try? await Task.sleep(nanoseconds: UInt64(max(0, ms) * 1_000_000))
                } else {
                    self.runStep(step, alone: false)
                }
            }
            let settle = self.options.double("script-settle") ?? 1500
            try? await Task.sleep(nanoseconds: UInt64(max(0, settle) * 1_000_000))
            if !self.finished { Output.fail("Nothing was captured. On screen: \(self.hint)", code: "waiting") }
        }
    }

    /// One scripted step, in global points. `alone` is a whole script of one step.
    func runStep(_ step: String, alone: Bool) {
        let parts = step.split(separator: ":", maxSplits: 1).map(String.init)
        guard parts.count == 2 else { Output.fail("bad --script") }
        let numbers = parts[1].split(separator: ",").compactMap { Double($0.trimmingCharacters(in: .whitespaces)) }
        let point = numbers.count >= 2 ? CGPoint(x: numbers[0], y: numbers[1]) : .zero
        switch (parts[0], numbers.count) {
        case ("down", 2):
            if mode == .ruler { rulerStart = point; rulerEnd = point }
            mouseDown(point)
        case ("drag", 2):
            if mode == .ruler { rulerEnd = point }
            mouseDragged(point)
        case ("up", 2):
            mouseUp(point)
        case ("move", 2):
            mouseMoved(point)
        case ("key", 1):
            keyDown(UInt16(numbers[0]))
        case ("rect", 4):
            let start = CGPoint(x: numbers[0], y: numbers[1])
            let end = CGPoint(x: numbers[0] + numbers[2], y: numbers[1] + numbers[3])
            // The same box again (Capture Again): it captures at once, whatever the setting.
            mouseDown(start)
            mouseDragged(end)
            guard let sel = selection else { Output.fail("That area is off screen.") }
            finishArea(sel, by: "script")
        case ("window", 2):
            mode = .window
            pointer = CGPoint(x: numbers[0], y: numbers[1])
            updateHover()
            guard let window = hoveredWindow else { Output.fail("No window at that point.") }
            finishWindow(window)
        case ("point", 2):
            finishColor(at: CGPoint(x: numbers[0], y: numbers[1]))
            Output.fail("No colour at that point.")
        case ("line", 4):
            let start = CGPoint(x: numbers[0], y: numbers[1])
            let end = CGPoint(x: numbers[2], y: numbers[3])
            mouseDown(start)
            rulerStart = start
            rulerEnd = end
            mouseDragged(end)
            mouseUp(end)
        case ("click", 2):
            let point = CGPoint(x: numbers[0], y: numbers[1])
            mouseMoved(point)
            mouseDown(point)
            mouseUp(point)
            // The pick may wait for the other app's answer; give it a few seconds.
            if alone {
                Task { @MainActor in
                    try? await Task.sleep(nanoseconds: 6_000_000_000)
                    if !self.finished { Output.fail("A click there picks nothing.") }
                }
            }
        default:
            Output.fail("bad --script")
        }
    }
}

/// Draws one display's frozen picture and the selection on top, and turns mouse events into
/// global points for the controller.
final class OverlayView: NSView {
    weak var controller: OverlayController?
    let displayIndex: Int

    init(frame: NSRect, controller: OverlayController, displayIndex: Int) {
        self.controller = controller
        self.displayIndex = displayIndex
        super.init(frame: frame)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .activeAlways, .inVisibleRect, .cursorUpdate], owner: self))
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func cursorUpdate(with event: NSEvent) { NSCursor.crosshair.set() }

    @MainActor private var info: OverlayScreen? {
        guard let c = controller, displayIndex < c.displays.count else { return nil }
        return c.displays[displayIndex].info
    }

    @MainActor func global(_ event: NSEvent) -> CGPoint {
        let p = convert(event.locationInWindow, from: nil)
        guard let info else { return .zero }
        return CGPoint(x: info.frame.minX + p.x, y: info.frame.minY + (bounds.height - p.y))
    }

    /// Global points to this view's (bottom-left) coordinates.
    @MainActor func local(_ r: CGRect) -> CGRect {
        guard let info else { return .zero }
        return CGRect(x: r.minX - info.frame.minX, y: bounds.height - (r.maxY - info.frame.minY), width: r.width, height: r.height)
    }

    @MainActor func local(_ p: CGPoint) -> CGPoint {
        guard let info else { return .zero }
        return CGPoint(x: p.x - info.frame.minX, y: bounds.height - (p.y - info.frame.minY))
    }

    override func mouseDown(with event: NSEvent) {
        MainActor.assumeIsolated {
            if controller?.mode == .window, event.timestamp < (controller?.inputReadyAt ?? 0) { return }
            window?.makeKey()
            let p = global(event)
            if controller?.mode == .ruler { controller?.rulerStart = p; controller?.rulerEnd = p }
            controller?.mouseDown(p)
        }
    }

    override func mouseDragged(with event: NSEvent) {
        MainActor.assumeIsolated {
            let p = global(event)
            if controller?.mode == .ruler { controller?.rulerEnd = p }
            controller?.mouseDragged(p)
        }
    }

    override func mouseUp(with event: NSEvent) { MainActor.assumeIsolated { controller?.mouseUp(global(event)) } }
    override func mouseMoved(with event: NSEvent) { MainActor.assumeIsolated { controller?.mouseMoved(global(event)) } }
    override func keyDown(with event: NSEvent) {
        MainActor.assumeIsolated {
            // Escape always works; held Return from the launcher must not select a target.
            if event.keyCode != 53, event.isARepeat || event.timestamp < (controller?.inputReadyAt ?? 0) { return }
            controller?.keyDown(event.keyCode)
        }
    }
    override func rightMouseDown(with event: NSEvent) { Output.cancelled("right click") }

    override func draw(_ dirtyRect: NSRect) {
        MainActor.assumeIsolated { drawOverlay() }
    }

    @MainActor private func drawOverlay() {
        guard let controller, let ctx = NSGraphicsContext.current?.cgContext, displayIndex < controller.displays.count else { return }
        let image = controller.displays[displayIndex].image
        ctx.interpolationQuality = .high
        ctx.draw(image, in: bounds)

        let dim = NSColor.black.withAlphaComponent(0.38)
        switch controller.mode {
        case .area, .select:
            if let sel = controller.selection, displayContains(sel) {
                let r = local(sel)
                let path = NSBezierPath(rect: bounds)
                path.append(NSBezierPath(rect: r))
                path.windingRule = .evenOdd
                dim.setFill(); path.fill()
                strokeSelection(r)
                drawLabel("\(Int((sel.width * scale).rounded())) × \(Int((sel.height * scale).rounded()))", near: CGPoint(x: r.maxX, y: r.minY - 6), below: true)
            } else if controller.selection == nil, controller.dragStart == nil,
                      let pick = controller.scrollPick, displayIntersects(pick.rect) {
                // Scrolling capture: what a click here would pick.
                dim.setFill(); bounds.fill()
                let r = local(pick.rect)
                NSGraphicsContext.saveGraphicsState()
                NSBezierPath(rect: r).setClip()
                ctx.draw(image, in: bounds)
                NSGraphicsContext.restoreGraphicsState()
                NSColor.systemBlue.withAlphaComponent(0.14).setFill(); r.fill()
                strokeSelection(r)
                // Above the outline's top right corner, where it never covers what will be captured.
                drawLabel(pick.name.isEmpty ? "Click to scroll this" : "Click to scroll this · \(pick.name)",
                          near: CGPoint(x: r.maxX, y: r.maxY + 6), below: false)
            } else {
                dim.setFill(); bounds.fill()
                if displayContains(controller.pointer) { drawCrosshair(local(controller.pointer)) }
            }
            drawHint(controller.hint)
        case .window:
            dim.setFill(); bounds.fill()
            if let window = controller.hoveredWindow, displayIntersects(window.frame) {
                let r = local(window.frame)
                NSGraphicsContext.saveGraphicsState()
                NSBezierPath(rect: r).setClip()
                ctx.draw(image, in: bounds)
                NSGraphicsContext.restoreGraphicsState()
                NSColor.systemBlue.withAlphaComponent(0.18).setFill(); r.fill()
                strokeSelection(r)
                let name = [window.owningApplication?.applicationName, window.title].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · ")
                if !name.isEmpty { drawLabel(name, near: CGPoint(x: r.minX, y: r.maxY + 6), below: false) }
            }
            drawHint(controller.hint)
        case .picker:
            if displayContains(controller.pointer) { drawLoupe(at: controller.pointer) }
            drawHint(controller.hint)
        case .ruler:
            if let a = controller.rulerStart, let b = controller.rulerEnd, displayContains(a) {
                let pa = local(a), pb = local(b)
                let line = NSBezierPath(); line.move(to: pa); line.line(to: pb); line.lineWidth = 2
                NSColor.black.withAlphaComponent(0.6).setStroke(); line.lineWidth = 4; line.stroke()
                NSColor.systemYellow.setStroke(); line.lineWidth = 2; line.stroke()
                let dx = abs(b.x - a.x) * scale, dy = abs(b.y - a.y) * scale
                drawLabel("\(Int(dx.rounded())) × \(Int(dy.rounded())) px · \(Int(hypot(dx, dy).rounded())) px", near: CGPoint(x: pb.x + 10, y: pb.y), below: false)
            } else if displayContains(controller.pointer) {
                drawCrosshair(local(controller.pointer))
            }
            drawHint(controller.hint)
        }
    }

    @MainActor private var scale: Double { info?.scale ?? 1 }

    @MainActor private func displayContains(_ p: CGPoint) -> Bool { info?.frame.contains(p) ?? false }
    @MainActor private func displayContains(_ r: CGRect) -> Bool { info?.frame.intersects(r) ?? false }
    @MainActor private func displayIntersects(_ r: CGRect) -> Bool { info?.frame.intersects(r) ?? false }

    private func strokeSelection(_ r: CGRect) {
        let outer = NSBezierPath(rect: r.insetBy(dx: -1, dy: -1)); outer.lineWidth = 1
        NSColor.black.withAlphaComponent(0.5).setStroke(); outer.stroke()
        let inner = NSBezierPath(rect: r); inner.lineWidth = 1.5
        NSColor.white.setStroke(); inner.stroke()
    }

    private func drawCrosshair(_ p: CGPoint) {
        let path = NSBezierPath()
        path.move(to: CGPoint(x: 0, y: p.y)); path.line(to: CGPoint(x: bounds.width, y: p.y))
        path.move(to: CGPoint(x: p.x, y: 0)); path.line(to: CGPoint(x: p.x, y: bounds.height))
        path.lineWidth = 1
        NSColor.white.withAlphaComponent(0.35).setStroke(); path.stroke()
    }

    private func drawLabel(_ text: String, near point: CGPoint, below: Bool) {
        let attributes: [NSAttributedString.Key: Any] = [.font: NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .semibold), .foregroundColor: NSColor.white]
        let size = (text as NSString).size(withAttributes: attributes)
        var origin = CGPoint(x: point.x - size.width - 12, y: below ? point.y - size.height - 6 : point.y)
        origin.x = max(6, min(origin.x, bounds.width - size.width - 18))
        origin.y = max(6, min(origin.y, bounds.height - size.height - 12))
        let box = CGRect(x: origin.x, y: origin.y, width: size.width + 12, height: size.height + 6)
        NSColor.black.withAlphaComponent(0.75).setFill()
        NSBezierPath(roundedRect: box, xRadius: 5, yRadius: 5).fill()
        (text as NSString).draw(at: CGPoint(x: box.minX + 6, y: box.minY + 3), withAttributes: attributes)
    }

    private func drawHint(_ text: String) {
        let attributes: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 13, weight: .medium), .foregroundColor: NSColor.white]
        let size = (text as NSString).size(withAttributes: attributes)
        let box = CGRect(x: (bounds.width - size.width) / 2 - 14, y: bounds.height - size.height - 60, width: size.width + 28, height: size.height + 12)
        NSColor.black.withAlphaComponent(0.7).setFill()
        NSBezierPath(roundedRect: box, xRadius: box.height / 2, yRadius: box.height / 2).fill()
        (text as NSString).draw(at: CGPoint(x: box.minX + 14, y: box.minY + 6), withAttributes: attributes)
    }

    /// A magnifier of the frozen pixels around the pointer, with the colour under it.
    @MainActor private func drawLoupe(at point: CGPoint) {
        guard let controller, let info, let ctx = NSGraphicsContext.current?.cgContext else { return }
        let image = controller.displays[displayIndex].image
        let cells = 15, zoom: CGFloat = 9
        let px = Int(((point.x - info.frame.minX) * info.scale).rounded(.down))
        let py = Int(((point.y - info.frame.minY) * info.scale).rounded(.down))
        let source = CGRect(x: px - cells / 2, y: py - cells / 2, width: cells, height: cells)
        let side = CGFloat(cells) * zoom
        let p = local(point)
        var box = CGRect(x: p.x + 24, y: p.y - side - 24, width: side, height: side)
        if box.maxX > bounds.width { box.origin.x = p.x - side - 24 }
        if box.minY < 0 { box.origin.y = p.y + 24 }
        if let piece = image.cropping(to: source) {
            ctx.saveGState()
            ctx.interpolationQuality = .none
            NSBezierPath(roundedRect: box, xRadius: 8, yRadius: 8).setClip()
            ctx.draw(piece, in: box)
            ctx.restoreGState()
        }
        let center = CGRect(x: box.minX + CGFloat(cells / 2) * zoom, y: box.minY + CGFloat(cells / 2) * zoom, width: zoom, height: zoom)
        NSColor.white.setStroke(); NSBezierPath(rect: center).stroke()
        let frame = NSBezierPath(roundedRect: box, xRadius: 8, yRadius: 8); frame.lineWidth = 2
        NSColor.white.withAlphaComponent(0.9).setStroke(); frame.stroke()
        if let (r, g, b) = controller.color(at: point) {
            drawLabel(String(format: "#%02X%02X%02X", r, g, b), near: CGPoint(x: box.maxX, y: box.minY - 4), below: true)
        }
    }
}
