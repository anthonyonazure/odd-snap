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
            Output.progress(["event": "started", "width": config.width, "height": config.height])
            if let limit = options.double("max-seconds") {
                DispatchQueue.main.asyncAfter(deadline: .now() + limit) { [weak self] in self?.stop(reason: "limit") }
            }
        } catch {
            Output.fail("Recording could not start: \(error.localizedDescription)")
        }
    }

    func stop(reason: String) {
        guard !stopping, let stream else { return }
        stopping = true
        Task {
            do { try await stream.stopCapture() } catch { Output.fail("Recording could not stop: \(error.localizedDescription)") }
            // recordingOutputDidFinishRecording reports the file; fall back if it never comes.
            try? await Task.sleep(nanoseconds: 8_000_000_000)
            self.finish()
        }
    }

    func recordingOutputDidFinishRecording(_ recordingOutput: SCRecordingOutput) { finish() }

    func recordingOutput(_ recordingOutput: SCRecordingOutput, didFailWithError error: Error) {
        Output.fail("Recording failed: \(error.localizedDescription)")
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        if !stopping { Output.fail("Recording stopped: \(error.localizedDescription)") }
    }

    private func finish() {
        let seconds = startedAt.map { Date().timeIntervalSince($0) } ?? 0
        guard FileManager.default.fileExists(atPath: out) else { Output.fail("The recording file was not written.") }
        Output.success(["path": out, "seconds": seconds])
    }

    private func even(_ value: Double) -> Int { max(2, Int(value.rounded()) / 2 * 2) }
}

/// Turns a recording into an animated GIF: --fps frames a second, at most --width pixels wide.
enum GifCommand {
    static func run(_ options: Options) -> Never {
        let input = options.required("in")
        let out = options.required("out")
        let fps = max(1, min(30, options.int("fps") ?? 12))
        let maxWidth = Double(options.int("width") ?? 960)
        runAsync {
            let asset = AVURLAsset(url: URL(fileURLWithPath: input))
            do {
                let duration = try await asset.load(.duration).seconds
                guard duration > 0 else { Output.fail("The recording is empty.") }
                let generator = AVAssetImageGenerator(asset: asset)
                generator.appliesPreferredTrackTransform = true
                generator.maximumSize = CGSize(width: maxWidth, height: maxWidth * 4)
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
                Output.success(["path": out, "frames": written])
            } catch {
                Output.fail("GIF conversion failed: \(error.localizedDescription)")
            }
        }
    }
}
