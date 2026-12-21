// Build with swiftc -parse-as-library. Launch only on an unlocked, dedicated test desktop.
// Provides two distinguishable capture targets and a real NSTextView paste receiver.
import AppKit

final class PasteReceiver: NSTextView {
    override func paste(_ sender: Any?) {
        super.paste(sender)
        var sizes: [[String: Int]] = []
        textStorage?.enumerateAttribute(.attachment, in: NSRange(location: 0, length: textStorage?.length ?? 0)) { value, _, _ in
            if let attachment = value as? NSTextAttachment,
               let image = attachment.image ?? (attachment.attachmentCell as? NSTextAttachmentCell)?.image {
                sizes.append(["width": Int(image.size.width), "height": Int(image.size.height)])
            }
        }
        let record: [String: Any] = ["event": "paste", "attachments": sizes, "characters": string.count]
        if let data = try? JSONSerialization.data(withJSONObject: record, options: [.sortedKeys]),
           let text = String(data: data, encoding: .utf8) {
            print(text)
            fflush(stdout)
        }
    }
}

@main
final class Fixture: NSObject, NSApplicationDelegate {
    var windows: [NSWindow] = []
    static func main() {
        let app = NSApplication.shared
        let delegate = Fixture()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let menu = NSMenu()
        let edit = NSMenuItem(title: "Edit", action: nil, keyEquivalent: "")
        let items = NSMenu(title: "Edit")
        items.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        items.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        items.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        edit.submenu = items
        menu.addItem(edit)
        NSApplication.shared.mainMenu = menu
        makeWindow("Capture sample A", CGRect(x: 40, y: 430, width: 340, height: 240), .systemRed, paste: false)
        makeWindow("Capture sample B", CGRect(x: 430, y: 390, width: 440, height: 300), .systemBlue, paste: false)
        makeWindow("Paste receiver", CGRect(x: 80, y: 40, width: 720, height: 280), .textBackgroundColor, paste: true)
    }

    func makeWindow(_ title: String, _ rect: CGRect, _ color: NSColor, paste: Bool) {
        let window = NSWindow(contentRect: rect, styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.title = title
        window.isReleasedWhenClosed = false
        let view: NSTextView = paste ? PasteReceiver(frame: CGRect(origin: .zero, size: rect.size)) : NSTextView(frame: CGRect(origin: .zero, size: rect.size))
        view.autoresizingMask = [.width, .height]
        view.backgroundColor = color
        view.isRichText = true
        view.importsGraphics = true
        view.font = .systemFont(ofSize: 24)
        view.string = paste ? "Paste a capture here with Command-V. Select all to replace it." : "\(title)\n\(Int(rect.width)) × \(Int(rect.height)) points\nSample content only"
        window.contentView = view
        window.makeKeyAndOrderFront(nil)
        windows.append(window)
    }
}
