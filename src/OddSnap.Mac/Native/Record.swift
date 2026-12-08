import AVFoundation
import AppKit
import ImageIO
import ScreenCaptureKit
import UniformTypeIdentifiers

/// Records the screen to an MP4 with ScreenCaptureKit (macOS 15 and later): a whole display, an
/// area of one (--x --y --width --height in global points), or one window (--window ID). System
/// audio (--system-audio) and the microphone (--microphone) are optional, as in the Windows app.
/// A "stop" line on standard input, a closed input or the time limit finishes the file cleanly.
enum RecordCommand {
    static func run(_ options: Options) -> Never {
        let out = options.required("out")
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        if #available(macOS 15.0, *) {
            let recorder = Recorder(options: options, out: out)
            Task { await recorder.start() }
            app.run()
        }
        Output.fail("Screen recording needs macOS 15 or later.")
    }
}

@available(macOS 15.0, *)
final class Recorder: NSObject, SCStreamDelegate, SCRecordingOutputDelegate, @unchecked Sendable {
    let options: Options
    let out: String
    var stream: SCStream?
    var startedAt: Date?
    var stopping = false
    // Stop can arrive while the capture is still starting; it is acted on once the start finishes.
    private let stateLock = NSLock()
    private var captureStarted = false
    private var stopRequested = false
    // Set while an early stop winds the capture down; the recorder's own complaints are then expected.
    private var cancellingEarly = false

    init(options: Options, out: String) {
        self.options = options
        self.out = out
    }

    func start() async {
        do {
            let content = try await SCK.content()
            let displays = SCK.displays(content)
            let config = SCStreamConfiguration()
            let fps = max(5, min(60, options.int("fps") ?? 30))
            config.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(fps))
            config.showsCursor = !options.flag("hide-cursor")
            config.queueDepth = 8
            config.capturesAudio = options.flag("system-audio")
            config.excludesCurrentProcessAudio = true
            config.captureMicrophone = options.flag("microphone")
            let filter: SCContentFilter
            var scale = 2.0

            if let windowId = options.int("window") {
                guard let window = content.windows.first(where: { $0.windowID == CGWindowID(windowId) }) else { Output.fail("That window is gone.") }
                filter = SCContentFilter(desktopIndependentWindow: window)
                scale = max(1, Double(SCShareableContent.info(for: filter).pointPixelScale))
                config.width = even(window.frame.width * scale)
                config.height = even(window.frame.height * scale)
            } else {
                let area: CGRect? = {
                    guard let x = options.double("x"), let y = options.double("y"),
                          let w = options.double("width"), let h = options.double("height") else { return nil }
                    return CGRect(x: x, y: y, width: w, height: h)
                }()
                let point = area.map { CGPoint(x: $0.midX, y: $0.midY) }
                guard let info = (point.flatMap { p in displays.first { $0.frame.contains(p) } }) ?? SCK.displayUnderPointer(displays) else {
                    Output.fail("No display found.")
                }
                filter = SCK.displayFilter(info.display, content)
                scale = info.scale
                if let area {
                    let local = area.offsetBy(dx: -info.frame.minX, dy: -info.frame.minY)
                    config.sourceRect = local
                    config.width = even(local.width * scale)
                    config.height = even(local.height * scale)
                } else {
                    config.width = even(info.frame.width * scale)
                    config.height = even(info.frame.height * scale)
                }
            }
            // Keep very large captures within what the encoder handles comfortably.
            let maxEdge = Double(options.int("max-edge") ?? 3840)
            let longest = Double(max(config.width, config.height))
            if longest > maxEdge {
                let shrink = maxEdge / longest
                config.width = even(Double(config.width) * shrink)
                config.height = even(Double(config.height) * shrink)
            }

            let stream = SCStream(filter: filter, configuration: config, delegate: self)
            let recordingConfig = SCRecordingOutputConfiguration()
            recordingConfig.outputURL = URL(fileURLWithPath: out)
            recordingConfig.outputFileType = .mp4
            recordingConfig.videoCodecType = .h264
            let recording = SCRecordingOutput(configuration: recordingConfig, delegate: self)
            try stream.addRecordingOutput(recording)
            self.stream = stream
            Lifeline.onStop { [weak self] command in self?.stop(reason: command) }
            try await stream.startCapture()
            startedAt = Date()
            let stopEarly = stateLock.withLock { () -> Bool in
                captureStarted = true
                return stopRequested
            }
            if stopEarly {
                // Stopped before anything was recorded: end cleanly and leave no file behind.
                stateLock.withLock {
                    cancellingEarly = true
                    stopping = true
                }
                try? await stream.stopCapture()
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                try? FileManager.default.removeItem(atPath: out)
                Output.cancelled("stopped before recording started")
            }
            Output.progress(["event": "started", "width": config.width, "height": config.height])
            if let limit = options.double("max-seconds") {
                DispatchQueue.main.asyncAfter(deadline: .now() + limit) { [weak self] in self?.stop(reason: "limit") }
            }
        } catch {
            Output.fail("Recording could not start: \(error.localizedDescription)")
        }
    }

    func stop(reason: String) {
        let deferred = stateLock.withLock { () -> Bool in
            if captureStarted { return false }
            stopRequested = true
            return true
        }
        if deferred { return }
        guard !stopping, let stream else { return }
        stopping = true
        Task {
            do { try await stream.stopCapture() } catch { Output.fail("Recording could not stop: \(error.localizedDescription)") }
            // recordingOutputDidFinishRecording reports the file; fall back if it never comes.
            try? await Task.sleep(nanoseconds: 8_000_000_000)
            self.finish()
        }
    }

    private var isCancellingEarly: Bool { stateLock.withLock { cancellingEarly } }

    func recordingOutputDidFinishRecording(_ recordingOutput: SCRecordingOutput) {
        if !isCancellingEarly { finish() }
    }

    func recordingOutput(_ recordingOutput: SCRecordingOutput, didFailWithError error: Error) {
        // An early stop ends the recording before its first frame, which the recorder reports as
        // a failure; that is the expected end of a cancel, not something to show.
        if isCancellingEarly { return }
        if stopping, let startedAt, Date().timeIntervalSince(startedAt) < 2 {
            // Stop came just after the start, before a first frame: the same clean cancel.
            try? FileManager.default.removeItem(atPath: out)
            Output.cancelled("stopped before anything was recorded")
        }
        Output.fail("Recording failed: \(error.localizedDescription)")
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        if !stopping && !isCancellingEarly { Output.fail("Recording stopped: \(error.localizedDescription)") }
    }

    private func finish() {
        let seconds = startedAt.map { Date().timeIntervalSince($0) } ?? 0
        guard FileManager.default.fileExists(atPath: out) else { Output.fail("The recording file was not written.") }
        Output.success(["path": out, "seconds": seconds])
    }

    private func even(_ value: Double) -> Int { max(2, Int(value.rounded()) / 2 * 2) }
}

/// Turns a recording into an animated GIF: --fps frames a second, at most --width pixels wide.
/// Apple's GIF writer keeps every frame in memory until the file is finished, so a long recording
/// gets fewer frames a second, then a smaller size, to stay within a memory budget; one too long
/// even then is refused (OddSnap keeps the MP4) rather than exhausting the Mac's memory.
enum GifCommand {
    /// Pixels (frames times width times height) the writer may hold: measured at roughly 11 bytes
    /// each, so a peak of about 650 MB.
    static let pixelBudget = 60_000_000.0
    static let minFps = 5
    static let minWidth = 480.0

    /// The frame rate and width to use, or nil when even the minimums would not fit the budget.
    static func plan(duration: Double, aspect: Double, fps: Int, width: Double) -> (fps: Int, width: Double)? {
        func cost(_ f: Int, _ w: Double) -> Double { duration * Double(f) * w * (w * aspect) }
        var f = fps, w = width
        while cost(f, w) > pixelBudget && f > minFps { f -= 1 }
        while cost(f, w) > pixelBudget && w > minWidth { w = max(minWidth, w - 40) }
        return cost(f, w) > pixelBudget ? nil : (f, w)
    }

    static func run(_ options: Options) -> Never {
        let input = options.required("in")
        let out = options.required("out")
        let requestedFps = max(1, min(30, options.int("fps") ?? 12))
        let maxWidth = Double(options.int("width") ?? 960)
        runAsync {
            let asset = AVURLAsset(url: URL(fileURLWithPath: input))
            do {
                let duration = try await asset.load(.duration).seconds
                guard duration > 0 else { Output.fail("The recording is empty.") }
                var natural = CGSize(width: maxWidth, height: maxWidth * 9 / 16)
                if let track = try await asset.loadTracks(withMediaType: .video).first {
                    let size = try await track.load(.naturalSize)
                    if size.width > 0 && size.height > 0 { natural = size }
                }
                let aspect = natural.height / natural.width
                guard let (fps, width) = plan(duration: duration, aspect: aspect, fps: requestedFps, width: min(maxWidth, natural.width)) else {
                    Output.fail("This recording is too long to turn into a GIF without running out of memory, so it was kept as an MP4. GIFs work for clips up to about a minute and a half.", code: "too-long")
                }
                let generator = AVAssetImageGenerator(asset: asset)
                generator.appliesPreferredTrackTransform = true
                generator.maximumSize = CGSize(width: width, height: width * 4)
                generator.requestedTimeToleranceBefore = .zero
                generator.requestedTimeToleranceAfter = CMTime(value: 1, timescale: CMTimeScale(fps * 2))
                let count = max(1, Int(duration * Double(fps)))
                guard let dest = CGImageDestinationCreateWithURL(URL(fileURLWithPath: out) as CFURL, UTType.gif.identifier as CFString, count, nil) else {
                    Output.fail("Could not create \(out).")
                }
                CGImageDestinationSetProperties(dest, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]] as CFDictionary)
                let frameProperties = [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFDelayTime: 1.0 / Double(fps)]] as CFDictionary
                var written = 0
                for index in 0..<count {
                    let time = CMTime(seconds: Double(index) / Double(fps), preferredTimescale: 600)
                    if let frame = try? await generator.image(at: time).image {
                        CGImageDestinationAddImage(dest, frame, frameProperties)
                        written += 1
                    }
                }
                guard written > 0, CGImageDestinationFinalize(dest) else { Output.fail("Could not write the GIF.") }
                var fields: [String: Any] = ["path": out, "frames": written, "fps": fps, "width": Int(width)]
                if fps < requestedFps || width < min(maxWidth, natural.width) {
                    fields["note"] = "To fit in memory, the GIF uses \(fps) frames a second at \(Int(width)) pixels wide."
                }
                Output.success(fields)
            } catch {
                Output.fail("GIF conversion failed: \(error.localizedDescription)")
            }
        }
    }
}

/// A recording's first frame as a PNG, for OddSnap's History and recording card: --in video
/// --out png --width pixels. Also reports the recording's length.
enum ThumbnailCommand {
    static func run(_ options: Options) -> Never {
        let input = options.required("in")
        let out = options.required("out")
        let width = Double(options.int("width") ?? 480)
        runAsync {
            let asset = AVURLAsset(url: URL(fileURLWithPath: input))
            do {
                let seconds = try await asset.load(.duration).seconds
                let generator = AVAssetImageGenerator(asset: asset)
                generator.appliesPreferredTrackTransform = true
                generator.maximumSize = CGSize(width: width, height: width * 4)
                let time = CMTime(seconds: min(0.2, max(0, seconds / 2)), preferredTimescale: 600)
                let frame = try await generator.image(at: time).image
                guard writePNG(frame, to: out, scale: 1) else { Output.fail("Could not write \(out).") }
                Output.success(["path": out, "width": frame.width, "height": frame.height, "seconds": seconds.isFinite ? seconds : 0])
            } catch {
                Output.fail("Could not read the recording: \(error.localizedDescription)")
            }
        }
    }
}
