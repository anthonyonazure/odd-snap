import ApplicationServices
import CoreGraphics

/// What a click picks for scrolling capture, in global top-left points.
struct ScrollPick {
    let rect: CGRect
    let name: String
    let windowID: CGWindowID
}

/// Finds the part of another app's window that scrolls, through accessibility (which scrolling
/// capture needs anyway, to scroll). A click on a list, document or web page picks the scroll area
/// around it; a click on a title bar or toolbar picks the window's biggest scroll area. Nil when
/// the app reports none, and the caller then uses the whole window.
enum ScrollAreaFinder {
    /// How many parents above the element under the point the scroll area may be.
    static let maxSteps = 25
    /// How many elements the search of a whole window may look at.
    static let maxVisited = 800
    /// A scroll area smaller than this on either side is a control, not content.
    static let minimumSide: CGFloat = 40
    /// The longest the whole search may take; past it the caller uses the whole window.
    static let budget: TimeInterval = 2.5

    static func area(pid: pid_t, at point: CGPoint, window: CGRect) -> CGRect? {
        let deadline = Date().addingTimeInterval(budget)
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 1)
        var hit: AXUIElement?
        guard AXUIElementCopyElementAtPosition(app, Float(point.x), Float(point.y), &hit) == .success,
              let start = hit else { return nil }
        var element = start
        var windowElement: AXUIElement?
        for _ in 0..<maxSteps where Date() < deadline {
            let role = string(element, kAXRoleAttribute)
            if role == kAXScrollAreaRole, let frame = usableFrame(element, in: window) { return frame }
            if role == kAXWindowRole { windowElement = element; break }
            guard let parent = child(element, kAXParentAttribute) else { break }
            element = parent
        }
        guard Date() < deadline, let root = windowElement ?? child(start, kAXWindowAttribute) else { return nil }
        return largestScrollArea(in: root, window: window, deadline: deadline)
    }

    /// The biggest scroll area in a window: its main content, for a click on its title bar or toolbar.
    static func largestScrollArea(in root: AXUIElement, window: CGRect, deadline: Date = .distantFuture) -> CGRect? {
        var queue = [root]
        var next = 0
        var best: CGRect?
        while next < queue.count, next < maxVisited, Date() < deadline {
            let element = queue[next]
            next += 1
            if string(element, kAXRoleAttribute) == kAXScrollAreaRole, let frame = usableFrame(element, in: window) {
                if best.map({ frame.width * frame.height > $0.width * $0.height }) ?? true { best = frame }
                continue // what is inside a scroll area is its content, not another candidate
            }
            queue.append(contentsOf: children(element))
        }
        return best
    }

    // MARK: Accessibility reads

    static func usableFrame(_ element: AXUIElement, in window: CGRect) -> CGRect? {
        guard let frame = frame(element) else { return nil }
        let visible = frame.intersection(window)
        guard !visible.isNull, visible.width >= minimumSide, visible.height >= minimumSide else { return nil }
        return visible
    }

    static func frame(_ element: AXUIElement) -> CGRect? {
        guard let position = axValue(element, kAXPositionAttribute), let size = axValue(element, kAXSizeAttribute) else { return nil }
        var origin = CGPoint.zero
        var extent = CGSize.zero
        guard AXValueGetValue(position, .cgPoint, &origin), AXValueGetValue(size, .cgSize, &extent) else { return nil }
        return CGRect(origin: origin, size: extent)
    }

    static func string(_ element: AXUIElement, _ name: String) -> String? {
        copy(element, name) as? String
    }

    static func child(_ element: AXUIElement, _ name: String) -> AXUIElement? {
        guard let value = copy(element, name), CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
        return unsafeDowncast(value, to: AXUIElement.self)
    }

    static func children(_ element: AXUIElement) -> [AXUIElement] {
        guard let value = copy(element, kAXChildrenAttribute), CFGetTypeID(value) == CFArrayGetTypeID() else { return [] }
        return (value as? [AnyObject] ?? []).compactMap {
            CFGetTypeID($0) == AXUIElementGetTypeID() ? unsafeDowncast($0, to: AXUIElement.self) : nil
        }
    }

    static func axValue(_ element: AXUIElement, _ name: String) -> AXValue? {
        guard let value = copy(element, name), CFGetTypeID(value) == AXValueGetTypeID() else { return nil }
        return unsafeDowncast(value, to: AXValue.self)
    }

    static func copy(_ element: AXUIElement, _ name: String) -> AnyObject? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success else { return nil }
        return value
    }
}
