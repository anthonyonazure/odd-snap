import AppKit
import SwiftUI

/// OddSnap's menu bar icon, owned by this helper for as long as OddSnap runs, in one of three
/// looks: "panel" (a rounded panel with big capture buttons), "menu" (the standard menu, with
/// symbols, sections and shortcuts) or "bar" (a compact row of icons). OddSnap sends the state
/// (look, labels already translated, shortcuts, delay, recording) as one JSON line on standard
/// input whenever it changes; this helper sends each choice back as a progress line. It also pops
/// up native menus for OddSnap's windows ("popup"). Standard input closing means OddSnap is gone.
enum MenuBarCommand {
    static func run(_ options: Options) -> Never {
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        let host = MenuBarHost()
        host.start()
        app.run()
        exit(0)
    }
}

struct MenuEntry: Decodable, Identifiable, Equatable {
    let id: String
    let title: String
    var short: String?
    var keys: String?
    var key: String?
    var mods: [String]?
    var group: String
}

struct DelayChoice: Decodable, Equatable {
    let seconds: Int
    let title: String
}

struct MenuState: Decodable, Equatable {
    var style: String = "panel"
    var recording: Bool = false
    var delay: Int = 0
    var items: [MenuEntry] = []
    var delays: [DelayChoice] = []
    var labels: [String: String] = [:]

    func label(_ key: String, _ fallback: String) -> String { labels[key] ?? fallback }
    func entries(_ group: String) -> [MenuEntry] { items.filter { $0.group == group } }
    func entry(_ id: String) -> MenuEntry? { items.first { $0.id == id } }
    var delayTitle: String { delays.first { $0.seconds == delay }?.title ?? "\(delay)" }

    private enum CodingKeys: String, CodingKey { case style, recording, delay, items, delays, labels }

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        style = try c.decodeIfPresent(String.self, forKey: .style) ?? "panel"
        recording = try c.decodeIfPresent(Bool.self, forKey: .recording) ?? false
        delay = try c.decodeIfPresent(Int.self, forKey: .delay) ?? 0
        items = try c.decodeIfPresent([MenuEntry].self, forKey: .items) ?? []
        delays = try c.decodeIfPresent([DelayChoice].self, forKey: .delays) ?? []
        labels = try c.decodeIfPresent([String: String].self, forKey: .labels) ?? [:]
    }
}

/// The symbol for each of OddSnap's actions (drawn by macOS, so nothing is bundled).
enum MenuSymbols {
    static func name(_ id: String, recording: Bool = false) -> String {
        switch id {
        case "capture-area": return "rectangle.dashed"
        case "capture-window": return "macwindow"
        case "capture-full-screen": return "display"
        case "capture-scrolling": return "scroll"
        case "record-screen": return recording ? "stop.circle.fill" : "record.circle"
        case "recognize-text": return "text.viewfinder"
        case "scan-code": return "qrcode.viewfinder"
        case "pick-color": return "eyedropper"
        case "ruler": return "ruler"
        case "sticker": return "scissors"
        case "upscale": return "arrow.up.left.and.arrow.down.right"
        case "history": return "clock.arrow.circlepath"
        case "open-folder": return "folder"
        case "settings": return "gearshape"
        case "check-updates": return "arrow.triangle.2.circlepath"
        case "about": return "info.circle"
        case "quit": return "power"
        case "delay": return "timer"
        case "copy": return "doc.on.doc"
        case "edit": return "pencil.tip"
        case "save": return "square.and.arrow.down"
        case "finder": return "folder"
        case "upload": return "icloud.and.arrow.up"
        case "link": return "link"
        case "ask-ai": return "sparkles"
        case "more": return "ellipsis"
        case "tools": return "wand.and.stars"
        case "keyboard": return "keyboard"
        case "lock": return "lock.shield"
        case "tool-arrow": return "arrow.up.right"
        case "tool-rect": return "rectangle"
        case "tool-pen": return "pencil"
        case "tool-highlighter": return "highlighter"
        case "tool-redact": return "rectangle.fill"
        case "undo": return "arrow.uturn.backward"
        case "redo": return "arrow.uturn.forward"
        case "play": return "play.fill"
        case "photo": return "photo.on.rectangle.angled"
        case "film": return "film"
        case "gif": return "square.stack.3d.down.right"
        case "xmark": return "xmark"
        case "trash": return "trash"
        case "translate": return "character.bubble"
        case "pin": return "pin"
        case "visual-search": return "eye"
        case "share": return "square.and.arrow.up"
        case "open-with": return "arrow.up.forward.app"
        case "copy-file": return "doc.badge.plus"
        case "capture-again": return "arrow.clockwise"
        case "record-area": return "record.circle"
        case "discard": return "trash"
        case "capture-menu": return "square.grid.2x2"
        default: return "circle"
        }
    }

    static func image(_ id: String, recording: Bool = false) -> NSImage? {
        NSImage(systemSymbolName: name(id, recording: recording), accessibilityDescription: nil)
    }

    /// OddSnap's own menu bar glyph, from the app's resources.
    static func appIcon() -> NSImage {
        let image = Bundle.main.url(forResource: "menubar-template", withExtension: "png").flatMap { NSImage(contentsOf: $0) }
            ?? NSImage(systemSymbolName: "camera.viewfinder", accessibilityDescription: "OddSnap")!
        image.size = NSSize(width: 18, height: 18)
        image.isTemplate = true
        return image
    }
}

/// Receives the choice from a popped-up menu.
final class MenuChooser: NSObject {
    var chosen = ""
    @objc func choose(_ sender: NSMenuItem) { chosen = sender.representedObject as? String ?? "" }
}

/// Holds the state the SwiftUI looks draw from, and sends choices back to OddSnap.
final class MenuModel: ObservableObject {
    @Published var state = MenuState()
    var choose: (String) -> Void = { _ in }
    var setDelay: (Int) -> Void = { _ in }
    var showMore: (NSView?) -> Void = { _ in }

    func nextDelay() {
        let choices = state.delays.map(\.seconds)
        guard !choices.isEmpty else { return }
        let index = choices.firstIndex(of: state.delay) ?? -1
        setDelay(choices[(index + 1) % choices.count])
    }
}

final class KeyablePanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

final class MenuBarHost: NSObject, NSMenuDelegate {
    private var statusItem: NSStatusItem!
    private let model = MenuModel()
    private var panel: NSPanel?
    private var globalMonitor: Any?
    private var localMonitor: Any?

    func start() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        statusItem.autosaveName = "OddSnap"
        if let button = statusItem.button {
            button.image = MenuSymbols.appIcon()
            button.toolTip = "OddSnap"
            button.target = self
            button.action = #selector(iconClicked(_:))
        }
        model.choose = { [weak self] id in self?.choose(id) }
        model.setDelay = { seconds in Output.progress(["event": "delay", "seconds": seconds]) }
        model.showMore = { [weak self] view in self?.showMoreMenu(from: view) }
        Thread.detachNewThread { [weak self] in
            while let line = readLine(strippingNewline: true) {
                DispatchQueue.main.async { self?.handle(line) }
            }
            // OddSnap's end closed: it quit or crashed, so the icon goes too.
            DispatchQueue.main.async { exit(0) }
        }
        Output.progress(["event": "ready"])
    }

    // ── Commands from OddSnap ────────────────────────────────────────────────

    private func handle(_ line: String) {
        guard let data = line.data(using: .utf8),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let type = object["type"] as? String else { return }
        switch type {
        case "state":
            if let state = try? JSONDecoder().decode(MenuState.self, from: data) { apply(state) }
        case "open":
            if object["at"] as? String == "pointer" { openAtPointer() } else { open() }
        case "close":
            closePanel()
            statusItem.menu?.cancelTracking()
        case "popup":
            let token = object["token"] as? String ?? ""
            let items = (object["items"] as? [[String: Any]] ?? []).compactMap { item -> (String, String)? in
                guard let id = item["id"] as? String, let title = item["title"] as? String else { return nil }
                return (id, title)
            }
            popup(token: token, items: items, at: Self.anchor(object))
        case "share", "open-with":
            guard let path = object["path"] as? String, FileManager.default.fileExists(atPath: path) else {
                Output.progress(["event": type, "error": "The file is no longer there."])
                break
            }
            let url = URL(fileURLWithPath: path)
            let point = Self.anchor(object) ?? NSEvent.mouseLocation
            if type == "share" { share(url, at: point) } else { openWith(url, at: point) }
        default:
            break
        }
    }

    private func apply(_ state: MenuState) {
        let styleChanged = state.style != model.state.style
        model.state = state
        if styleChanged { closePanel() }
        // The standard menu is attached to the icon so it opens at once and highlights the icon;
        // the other looks open from the icon's click.
        statusItem.menu = state.style == "menu" ? buildMenu(state) : nil
    }

    /// Opens the look through the icon's own click, exactly as a person does.
    private func open() {
        if panel == nil { statusItem.button?.performClick(nil) }
    }

    /// The capture menu shortcut: the same look, opened where the pointer is. The standard menu
    /// pops up at the pointer; the panel and the icon bar open with their corner there.
    private func openAtPointer() {
        closePanel()
        statusItem.menu?.cancelTracking()
        let pointer = NSEvent.mouseLocation
        if model.state.style == "menu" {
            let menu = buildMenu(model.state)
            menu.popUp(positioning: nil, at: Self.fitted(pointer, for: menu), in: nil)
        } else {
            showPanel(at: pointer)
        }
    }

    @objc private func iconClicked(_ sender: Any?) {
        if panel != nil { closePanel() } else { showPanel() }
    }

    private func choose(_ id: String) {
        // Close first, so nothing of the panel is on screen when a capture freezes it.
        closePanel()
        Output.progress(["event": "action", "id": id])
    }

    @objc private func menuItemChosen(_ sender: NSMenuItem) {
        if let id = sender.representedObject as? String { choose(id) }
    }

    @objc private func delayChosen(_ sender: NSMenuItem) {
        Output.progress(["event": "delay", "seconds": sender.tag])
    }

    // ── The standard menu ────────────────────────────────────────────────────

    private func menuItem(_ entry: MenuEntry, recording: Bool) -> NSMenuItem {
        let item = NSMenuItem(title: entry.title, action: #selector(menuItemChosen(_:)), keyEquivalent: entry.key ?? "")
        item.target = self
        item.representedObject = entry.id
        var mask: NSEvent.ModifierFlags = []
        for mod in entry.mods ?? [] {
            switch mod {
            case "control": mask.insert(.control)
            case "option": mask.insert(.option)
            case "shift": mask.insert(.shift)
            case "command": mask.insert(.command)
            default: break
            }
        }
        item.keyEquivalentModifierMask = mask
        item.image = MenuSymbols.image(entry.id, recording: recording)
        Self.showImage(item)
        return item
    }

    /// macOS 27 hides menu symbols unless an item asks for them. Set by name so the helper still
    /// builds with older SDKs; 1 is NSMenuItemImageVisibilityVisible.
    static func showImage(_ item: NSMenuItem) {
        if item.responds(to: NSSelectorFromString("setPreferredImageVisibility:")) {
            item.setValue(1, forKey: "preferredImageVisibility")
        }
    }

    private func header(_ title: String) -> NSMenuItem {
        if #available(macOS 14.0, *) { return NSMenuItem.sectionHeader(title: title) }
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.isEnabled = false
        return item
    }

    private func buildMenu(_ state: MenuState) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.addItem(header(state.label("capture", "Capture")))
        for entry in state.entries("capture") { menu.addItem(menuItem(entry, recording: state.recording)) }
        menu.addItem(.separator())
        menu.addItem(header(state.label("tools", "Tools")))
        for entry in state.entries("tools") { menu.addItem(menuItem(entry, recording: state.recording)) }
        menu.addItem(.separator())
        let delay = NSMenuItem(title: state.label("delay", "Capture Delay"), action: nil, keyEquivalent: "")
        delay.image = MenuSymbols.image("delay")
        Self.showImage(delay)
        let delays = NSMenu()
        for choice in state.delays {
            let item = NSMenuItem(title: choice.title, action: #selector(delayChosen(_:)), keyEquivalent: "")
            item.target = self
            item.tag = choice.seconds
            item.state = choice.seconds == state.delay ? .on : .off
            delays.addItem(item)
        }
        delay.submenu = delays
        menu.addItem(delay)
        for entry in state.entries("library") { menu.addItem(menuItem(entry, recording: false)) }
        menu.addItem(.separator())
        for entry in state.entries("app") { menu.addItem(menuItem(entry, recording: false)) }
        return menu
    }

    /// Where to pop up a menu so all of it shows: its top-left corner at the point, moved up when
    /// it would run past the bottom of the screen, where macOS would otherwise make it scroll.
    private static func fitted(_ point: NSPoint, for menu: NSMenu) -> NSPoint {
        guard let screen = NSScreen.screens.first(where: { $0.frame.contains(point) }) ?? NSScreen.main else { return point }
        let visible = screen.visibleFrame
        var fitted = point
        if fitted.y - menu.size.height < visible.minY {
            fitted.y = min(visible.maxY, visible.minY + menu.size.height)
        }
        return fitted
    }

    /// A message's x and y, which OddSnap measures from the top left of the main display, as an
    /// AppKit point (from the bottom left). Nil when the message has none.
    private static func anchor(_ object: [String: Any]) -> NSPoint? {
        guard let x = object["x"] as? Double, let y = object["y"] as? Double, let primary = NSScreen.screens.first else { return nil }
        return NSPoint(x: x, y: primary.frame.height - y)
    }

    // ── Share and Open In, for the card after a capture ───────────────────────

    private var shareAnchor: NSPanel?
    private var sharePicker: NSSharingServicePicker?

    /// The Mac's own Share menu for a file (AirDrop, Mail, Messages, Notes and the rest), at a point.
    private func share(_ url: URL, at point: NSPoint) {
        shareAnchor?.orderOut(nil)
        // The picker opens from a view, so a one-point clear panel stands at the point for it.
        let anchor = NSPanel(contentRect: NSRect(x: point.x, y: point.y - 1, width: 1, height: 1),
                             styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        anchor.isOpaque = false
        anchor.backgroundColor = .clear
        anchor.hasShadow = false
        anchor.level = .popUpMenu
        anchor.orderFrontRegardless()
        let picker = NSSharingServicePicker(items: [url])
        picker.delegate = self
        shareAnchor = anchor
        sharePicker = picker
        if let view = anchor.contentView {
            picker.show(relativeTo: view.bounds, of: view, preferredEdge: .minY)
        }
    }

    /// A menu of the apps that can open the file, the default first; the chosen one opens it.
    private func openWith(_ url: URL, at point: NSPoint) {
        let workspace = NSWorkspace.shared
        let preferred = workspace.urlForApplication(toOpen: url)
        var apps = workspace.urlsForApplications(toOpen: url).filter { $0 != preferred }
        apps.sort { FileManager.default.displayName(atPath: $0.path).localizedCaseInsensitiveCompare(FileManager.default.displayName(atPath: $1.path)) == .orderedAscending }
        if let preferred { apps.insert(preferred, at: 0) }
        let menu = NSMenu()
        menu.autoenablesItems = false
        let chooser = MenuChooser()
        for app in apps.prefix(30) {
            let name = FileManager.default.displayName(atPath: app.path).replacingOccurrences(of: ".app", with: "")
            let item = NSMenuItem(title: app == preferred ? "\(name) (default)" : name, action: #selector(MenuChooser.choose(_:)), keyEquivalent: "")
            item.target = chooser
            item.representedObject = app.path
            let icon = workspace.icon(forFile: app.path)
            icon.size = NSSize(width: 16, height: 16)
            item.image = icon
            Self.showImage(item)
            menu.addItem(item)
            if app == preferred && apps.count > 1 { menu.addItem(.separator()) }
        }
        if apps.isEmpty {
            let none = NSMenuItem(title: "No app can open this file", action: nil, keyEquivalent: "")
            none.isEnabled = false
            menu.addItem(none)
        }
        menu.popUp(positioning: nil, at: Self.fitted(point, for: menu), in: nil)
        guard !chooser.chosen.isEmpty else {
            Output.progress(["event": "open-with", "app": ""])
            return
        }
        let app = URL(fileURLWithPath: chooser.chosen)
        workspace.open([url], withApplicationAt: app, configuration: NSWorkspace.OpenConfiguration()) { _, error in
            DispatchQueue.main.async {
                Output.progress(["event": "open-with", "app": app.lastPathComponent, "error": error?.localizedDescription ?? ""])
            }
        }
    }

    /// A native menu for one of OddSnap's own windows (the capture card's More button), at the pointer.
    private func popup(token: String, items: [(String, String)], at anchor: NSPoint?) {
        let menu = NSMenu()
        menu.autoenablesItems = false
        let chooser = MenuChooser()
        for (id, title) in items {
            if id == "-" {
                menu.addItem(.separator())
                continue
            }
            let item = NSMenuItem(title: title, action: #selector(MenuChooser.choose(_:)), keyEquivalent: "")
            item.target = chooser
            item.representedObject = id
            item.image = MenuSymbols.image(id)
            Self.showImage(item)
            menu.addItem(item)
        }
        menu.popUp(positioning: nil, at: Self.fitted(anchor ?? NSEvent.mouseLocation, for: menu), in: nil)
        Output.progress(["event": "popup", "token": token, "id": chooser.chosen])
    }

    // ── The panel and the icon bar ───────────────────────────────────────────

    private func showPanel(at pointer: NSPoint? = nil) {
        guard let button = statusItem.button, let window = button.window else { return }
        let iconFrame = window.convertToScreen(button.convert(button.bounds, to: nil))
        let screen = pointer.flatMap { p in NSScreen.screens.first { $0.frame.contains(p) } } ?? window.screen ?? NSScreen.main!
        let root: AnyView = model.state.style == "bar"
            ? AnyView(IconBarView(model: model).padding(12))
            : AnyView(PanelView(model: model).padding(12))
        let host = NSHostingView(rootView: root)
        host.frame.size = host.fittingSize
        let panel = KeyablePanel(contentRect: NSRect(origin: .zero, size: host.fittingSize),
                                 styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.level = .popUpMenu
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.contentView = host
        let size = panel.frame.size
        let visible = screen.visibleFrame
        if let pointer {
            // The look's top-left corner at the pointer (the transparent padding is 12 points),
            // kept fully on the screen the pointer is on.
            let x = min(max(visible.minX + 4, pointer.x - 12), visible.maxX - size.width - 4)
            let y = min(max(visible.minY + 4, pointer.y - size.height + 12), visible.maxY - size.height - 4)
            panel.setFrameOrigin(NSPoint(x: x, y: y))
        } else {
            var x = model.state.style == "bar" ? iconFrame.minX - 24 : iconFrame.midX - size.width / 2
            x = min(max(visible.minX + 4, x), visible.maxX - size.width - 4)
            // The padding around the look is transparent, so the panel's top edge sits just under the bar.
            panel.setFrameOrigin(NSPoint(x: x, y: iconFrame.minY - size.height + 8))
        }
        panel.orderFrontRegardless()
        panel.makeKey()
        self.panel = panel
        if pointer == nil { button.highlight(true) }
        globalMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
            self?.closePanel()
        }
        localMonitor = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { [weak self] event in
            if event.keyCode == 53 { // Esc
                self?.closePanel()
                return nil
            }
            return event
        }
    }

    private func closePanel() {
        if let globalMonitor { NSEvent.removeMonitor(globalMonitor) }
        if let localMonitor { NSEvent.removeMonitor(localMonitor) }
        globalMonitor = nil
        localMonitor = nil
        panel?.orderOut(nil)
        panel = nil
        statusItem.button?.highlight(false)
    }

    private func showMoreMenu(from view: NSView?) {
        let menu = NSMenu()
        menu.autoenablesItems = false
        for entry in model.state.entries("library") + model.state.entries("app") {
            menu.addItem(menuItem(entry, recording: false))
        }
        let point = NSEvent.mouseLocation
        menu.popUp(positioning: nil, at: point, in: nil)
    }
}

// ── SwiftUI looks ──────────────────────────────────────────────────────────────

private struct HoverHighlight: ViewModifier {
    var radius: CGFloat
    var base: Double
    @State private var hovered = false
    func body(content: Content) -> some View {
        content
            .background(RoundedRectangle(cornerRadius: radius, style: .continuous).fill(Color.primary.opacity(hovered ? base + 0.08 : base)))
            .contentShape(RoundedRectangle(cornerRadius: radius, style: .continuous))
            .onHover { hovered = $0 }
    }
}

private extension View {
    func hoverTile(radius: CGFloat, base: Double = 0.07) -> some View { modifier(HoverHighlight(radius: radius, base: base)) }
}

/// B: a rounded, translucent panel with big capture buttons and the tools below.
struct PanelView: View {
    @ObservedObject var model: MenuModel

    var body: some View {
        let state = model.state
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 8) {
                Image(nsImage: MenuSymbols.appIcon()).renderingMode(.template).resizable().frame(width: 16, height: 16)
                Text("OddSnap").font(.system(size: 13, weight: .semibold))
                Spacer()
                ForEach(state.entries("library") + state.entries("app").filter { $0.id == "settings" }) { entry in
                    Button { model.choose(entry.id) } label: {
                        Image(systemName: MenuSymbols.name(entry.id)).font(.system(size: 13)).foregroundStyle(.secondary)
                            .frame(width: 28, height: 24)
                    }
                    .buttonStyle(.plain)
                    .hoverTile(radius: 12, base: 0.05)
                    .help(entry.title)
                    .accessibilityLabel(entry.title)
                }
            }
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 3), spacing: 8) {
                ForEach(state.entries("capture")) { entry in
                    Button { model.choose(entry.id) } label: { tile(entry, state: state) }.buttonStyle(.plain)
                }
                Button { model.nextDelay() } label: {
                    VStack(spacing: 5) {
                        Image(systemName: "timer").font(.system(size: 22)).frame(height: 26)
                        Text(state.label("delayShort", "Delay")).font(.system(size: 12, weight: .medium))
                        Text(state.delayTitle).font(.system(size: 10)).foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, minHeight: 78)
                    .hoverTile(radius: 12)
                }
                .buttonStyle(.plain)
                .help(state.label("delay", "Capture Delay"))
            }
            Text(state.label("tools", "Tools").uppercased()).font(.system(size: 10, weight: .semibold)).foregroundStyle(.secondary).padding(.top, 2)
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: 2), spacing: 6) {
                ForEach(state.entries("tools")) { entry in
                    Button { model.choose(entry.id) } label: {
                        HStack(spacing: 6) {
                            Image(systemName: MenuSymbols.name(entry.id)).font(.system(size: 13)).frame(width: 18)
                            Text(entry.short ?? entry.title).font(.system(size: 12)).lineLimit(1)
                            Spacer(minLength: 0)
                        }
                        .padding(.horizontal, 10).frame(height: 30)
                        .hoverTile(radius: 8, base: 0.05)
                    }
                    .buttonStyle(.plain)
                    .help(entry.title + (entry.keys.map { "  \($0)" } ?? ""))
                }
            }
            Divider().padding(.vertical, 2)
            HStack(spacing: 12) {
                ForEach(state.entries("app").filter { $0.id != "settings" }) { entry in
                    if entry.id == "quit" { Spacer() }
                    Button { model.choose(entry.id) } label: {
                        Text(entry.title).font(.system(size: 11)).foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        .padding(14)
        .frame(width: 330)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).strokeBorder(Color.primary.opacity(0.12)))
        .shadow(color: .black.opacity(0.25), radius: 10, y: 4)
    }

    private func tile(_ entry: MenuEntry, state: MenuState) -> some View {
        let recording = entry.id == "record-screen" && state.recording
        return VStack(spacing: 5) {
            Image(systemName: MenuSymbols.name(entry.id, recording: recording)).font(.system(size: 22))
                .foregroundStyle(entry.id == "record-screen" ? Color.red : Color.primary)
                .frame(height: 26)
            Text(entry.short ?? entry.title).font(.system(size: 12, weight: .medium)).lineLimit(1)
            Text(entry.keys ?? " ").font(.system(size: 10)).foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, minHeight: 78)
        .hoverTile(radius: 12)
        .help(entry.title)
    }
}

/// C: a compact row of icons, with the name of the one under the pointer shown below it.
struct IconBarView: View {
    @ObservedObject var model: MenuModel
    @State private var hovered: String?

    var body: some View {
        let state = model.state
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 2) {
                ForEach(state.entries("capture")) { entry in
                    icon(entry.id, label: entry.title, recording: state.recording, tint: entry.id == "record-screen" ? .red : nil) { model.choose(entry.id) }
                }
                divider
                ForEach(state.entries("tools")) { entry in icon(entry.id, label: entry.title) { model.choose(entry.id) } }
                divider
                icon("delay", label: "\(state.label("delay", "Capture Delay")), \(state.delayTitle)") { model.nextDelay() }
                if let history = state.entry("history") { icon(history.id, label: history.title) { model.choose(history.id) } }
                if let settings = state.entry("settings") { icon(settings.id, label: settings.title) { model.choose(settings.id) } }
                icon("more", label: state.label("more", "More")) { model.showMore(nil) }
            }
            .padding(.horizontal, 8).frame(height: 44)
            .background(.regularMaterial, in: Capsule())
            .overlay(Capsule().strokeBorder(Color.primary.opacity(0.12)))
            .shadow(color: .black.opacity(0.25), radius: 10, y: 4)
            HStack(spacing: 8) {
                Text(hoverTitle(state)).font(.system(size: 12, weight: .medium))
                if let keys = hoverKeys(state) { Text(keys).font(.system(size: 11)).foregroundStyle(.secondary) }
            }
            .padding(.horizontal, 10).frame(height: 26)
            .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 7, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 7, style: .continuous).strokeBorder(Color.primary.opacity(0.12)))
            .padding(.leading, 4)
        }
    }

    private func hoverTitle(_ state: MenuState) -> String {
        let id = hovered ?? "capture-area"
        switch id {
        case "delay": return "\(state.label("delay", "Capture Delay")): \(state.delayTitle)"
        case "more": return state.label("more", "More")
        default: return state.entry(id)?.title ?? ""
        }
    }

    private func hoverKeys(_ state: MenuState) -> String? { state.entry(hovered ?? "capture-area")?.keys }

    private var divider: some View { Rectangle().fill(Color.primary.opacity(0.15)).frame(width: 1, height: 22).padding(.horizontal, 5) }

    private func icon(_ id: String, label: String, recording: Bool = false, tint: Color? = nil, run: @escaping () -> Void) -> some View {
        Button(action: run) {
            Image(systemName: MenuSymbols.name(id, recording: recording)).font(.system(size: 15))
                .foregroundStyle(tint ?? .primary)
                .frame(width: 32, height: 32)
                .background(Circle().fill(Color.primary.opacity(hovered == id ? 0.12 : 0)))
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label)
        .onHover { inside in
            if inside { hovered = id } else if hovered == id { hovered = nil }
        }
    }
}

extension MenuBarHost: NSSharingServicePickerDelegate {
    func sharingServicePicker(_ picker: NSSharingServicePicker, didChoose service: NSSharingService?) {
        Output.progress(["event": "share", "service": service?.title ?? ""])
        // Some services (AirDrop) present from the anchor, so it stays a moment after a choice.
        let anchor = shareAnchor
        DispatchQueue.main.asyncAfter(deadline: .now() + (service == nil ? 0 : 30)) {
            anchor?.orderOut(nil)
        }
    }
}

/// Renders symbols to PNG files for OddSnap's windows (--names a,b --size pixels --out dir): black
/// shapes on transparent, which the app tints for light or dark mode.
enum SymbolsCommand {
    static func run(_ options: Options) -> Never {
        let out = options.required("out")
        let pixels = Double(options.int("size") ?? 40)
        let names = (options.string("ids") ?? "").split(separator: ",").map(String.init)
        try? FileManager.default.createDirectory(atPath: out, withIntermediateDirectories: true)
        var written: [String] = []
        for id in names {
            let config = NSImage.SymbolConfiguration(pointSize: pixels / 2, weight: .regular)
            guard let symbol = MenuSymbols.image(id)?.withSymbolConfiguration(config) else { continue }
            let size = symbol.size
            guard let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int((size.width * 2).rounded(.up)), pixelsHigh: Int((size.height * 2).rounded(.up)),
                                             bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
                                             colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { continue }
            rep.size = size
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
            symbol.draw(in: NSRect(origin: .zero, size: size))
            NSGraphicsContext.restoreGraphicsState()
            let path = (out as NSString).appendingPathComponent("\(id).png")
            if let png = rep.representation(using: .png, properties: [:]), (try? png.write(to: URL(fileURLWithPath: path))) != nil {
                written.append(path)
            }
        }
        Output.success(["paths": written])
    }
}
