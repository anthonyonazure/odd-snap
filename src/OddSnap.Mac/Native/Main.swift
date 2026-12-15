// OddSnap native helper: the parts of OddSnap for Mac that need Apple frameworks (ScreenCaptureKit,
// Vision, Translation, VideoToolbox) and therefore Swift. The C# app starts it for one job at a
// time, reads one JSON line from its standard output, and keeps its standard input open: when that
// input closes (OddSnap quit or crashed) the helper stops, so a frozen overlay can never outlive the
// app. OddSnap is free software under GPL-3.0-or-later.

import AppKit
import Foundation

@main
struct OddSnapNative {
    static func main() {
        let args = Array(CommandLine.arguments.dropFirst())
        guard let command = args.first else {
            Output.fail("usage: oddsnap-native <command> [options]")
        }
        let options = Options(Array(args.dropFirst()))
        // Long-running jobs end when OddSnap's end of standard input closes; quick ones just finish.
        let watchesInput = ["overlay", "record", "scroll-capture"].contains(command)
        Lifeline.start(timeoutSeconds: options.double("timeout") ?? 600, watchInput: watchesInput)

        switch command {
        case "probe":
            Probe.run()
        case "displays":
            CaptureCommands.listDisplays()
        case "capture-display":
            CaptureCommands.captureDisplay(options)
        case "overlay":
            OverlayCommand.run(options)
        case "ocr":
            VisionCommands.ocr(options)
        case "barcodes":
            VisionCommands.barcodes(options)
        case "subject":
            VisionCommands.subject(options)
        case "upscale":
            UpscaleCommand.run(options)
        case "translate":
            TranslateCommand.translate(options)
        case "translation-languages":
            TranslateCommand.languages()
        case "translate-selftest":
            TranslateSelfTest.run()
        case "record":
            RecordCommand.run(options)
        case "gif":
            GifCommand.run(options)
        case "thumbnail":
            ThumbnailCommand.run(options)
        case "scroll-capture":
            ScrollCommand.run(options)
        case "scroll-selftest":
            ScrollSelfTest.run()
        case "menubar":
            MenuBarCommand.run(options)
        case "symbols":
            SymbolsCommand.run(options)
        case "version":
            Output.success(["version": "1"])
        default:
            Output.fail("unknown command \(command)")
        }
    }
}

/// `--name value` and `--flag` options.
struct Options {
    private var values: [String: String] = [:]
    private var flags: Set<String> = []

    init(_ args: [String]) {
        var i = 0
        while i < args.count {
            let arg = args[i]
            if arg.hasPrefix("--") {
                let name = String(arg.dropFirst(2))
                if i + 1 < args.count, !args[i + 1].hasPrefix("--") {
                    values[name] = args[i + 1]
                    i += 2
                    continue
                }
                flags.insert(name)
            }
            i += 1
        }
    }

    func string(_ name: String) -> String? { values[name] }
    func double(_ name: String) -> Double? { values[name].flatMap(Double.init) }
    func int(_ name: String) -> Int? { values[name].flatMap(Int.init) }
    func flag(_ name: String) -> Bool { flags.contains(name) || values[name] == "true" }

    func required(_ name: String) -> String {
        guard let value = values[name], !value.isEmpty else { Output.fail("missing --\(name)") }
        return value
    }
}

/// The one JSON line the helper prints, then exits.
enum Output {
    private static let lock = NSLock()
    private static var done = false

    static func success(_ fields: [String: Any]) -> Never {
        var all = fields
        if all["status"] == nil { all["status"] = "ok" }
        emit(all, code: 0)
    }

    static func cancelled(_ reason: String = "cancelled") -> Never {
        emit(["status": "cancelled", "reason": reason], code: 0)
    }

    /// `code` names an expected outcome the app words for itself (for example "no-subject"), so it
    /// can tell "this picture has nothing to cut out" apart from a real failure.
    static func fail(_ message: String, code: String? = nil) -> Never {
        var fields: [String: Any] = ["status": "error", "error": message]
        if let code { fields["code"] = code }
        emit(fields, code: 1)
    }

    private static func emit(_ fields: [String: Any], code: Int32) -> Never {
        lock.lock()
        if !done {
            done = true
            if let data = try? JSONSerialization.data(withJSONObject: fields, options: [.sortedKeys]),
               let text = String(data: data, encoding: .utf8) {
                FileHandle.standardOutput.write((text + "\n").data(using: .utf8)!)
            }
        }
        lock.unlock()
        exit(code)
    }

    /// A progress line for long jobs (scrolling, recording); C# reads them as they come.
    static func progress(_ fields: [String: Any]) {
        var all = fields
        all["status"] = "progress"
        if let data = try? JSONSerialization.data(withJSONObject: all, options: [.sortedKeys]),
           let text = String(data: data, encoding: .utf8) {
            lock.lock()
            if !done { FileHandle.standardOutput.write((text + "\n").data(using: .utf8)!) }
            lock.unlock()
        }
    }
}

/// Keeps the helper tied to OddSnap: a closed standard input, a parent that went away, or the time
/// limit ends it. Commands that need a clean finish (recording) register a stop handler and also
/// receive "stop" and "cancel" lines on standard input.
enum Lifeline {
    private static var stopHandler: ((String) -> Void)?
    // A "stop" that came before the command registered its handler (Stop pressed very early).
    private static var pendingStop = false
    private static let lock = NSLock()

    static func onStop(_ handler: @escaping (String) -> Void) {
        lock.lock()
        stopHandler = handler
        let early = pendingStop
        pendingStop = false
        lock.unlock()
        if early { handler("stop") }
    }

    static func start(timeoutSeconds: Double, watchInput: Bool) {
        let parent = getppid()
        if watchInput { Thread.detachNewThread {
            while let line = readLine(strippingNewline: true) {
                let command = line.trimmingCharacters(in: .whitespaces).lowercased()
                if command == "stop" || command == "cancel" { deliver(command) }
            }
            deliver("eof")
            // Give a stop handler a moment to finish files, then go.
            Thread.sleep(forTimeInterval: 5)
            Output.cancelled("input closed")
        } }
        Thread.detachNewThread {
            let deadline = Date().addingTimeInterval(timeoutSeconds)
            while Date() < deadline {
                if getppid() != parent { deliver("eof"); Thread.sleep(forTimeInterval: 5); Output.cancelled("parent gone") }
                Thread.sleep(forTimeInterval: 1)
            }
            deliver("timeout")
            Thread.sleep(forTimeInterval: 5)
            Output.cancelled("timed out")
        }
    }

    private static func deliver(_ command: String) {
        lock.lock()
        let handler = stopHandler
        if handler == nil && command == "stop" { pendingStop = true }
        lock.unlock()
        if let handler {
            handler(command)
        } else if command != "stop" {
            Output.cancelled(command)
        }
    }
}

/// Runs async work from the synchronous entry point while keeping the main run loop alive, which
/// ScreenCaptureKit and AppKit callbacks need.
func runAsync(_ body: @escaping () async -> Never) -> Never {
    Task { await body() }
    RunLoop.main.run()
    exit(0)
}

/// Writes a CGImage as PNG, marked with the display's pixel density so it pastes at its real size.
func writePNG(_ image: CGImage, to path: String, scale: Double) -> Bool {
    let url = URL(fileURLWithPath: path)
    guard let dest = CGImageDestinationCreateWithURL(url as CFURL, "public.png" as CFString, 1, nil) else { return false }
    let dpi = 72.0 * max(1, scale)
    let properties: [CFString: Any] = [kCGImagePropertyDPIWidth: dpi, kCGImagePropertyDPIHeight: dpi]
    CGImageDestinationAddImage(dest, image, properties as CFDictionary)
    return CGImageDestinationFinalize(dest)
}

func loadImage(_ path: String) -> CGImage? {
    guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil) else { return nil }
    return CGImageSourceCreateImageAtIndex(source, 0, nil)
}
