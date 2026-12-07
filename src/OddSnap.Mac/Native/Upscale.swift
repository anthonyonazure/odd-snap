import AppKit
import CoreImage
import CoreVideo
import VideoToolbox

/// Enlarges an image on the Mac itself. On macOS 26 and later it uses Apple's machine-learning
/// super-resolution scaler (VideoToolbox) when the Mac supports it and its model is present
/// (--allow-download fetches the model from Apple first). Otherwise it falls back to plain
/// high-quality resampling, and says so in the result's "engine" field.
enum UpscaleCommand {
    static func run(_ options: Options) -> Never {
        let input = options.required("in")
        let out = options.required("out")
        let factor = max(2, min(4, options.int("scale") ?? 2))
        guard let image = loadImage(input) else { Output.fail("Could not read \(input).") }
        runAsync {
            var note = ""
            if #available(macOS 26.0, *) {
                do {
                    if let result = try await superResolution(image, factor: factor, allowDownload: options.flag("allow-download")) {
                        finish(result, out: out, engine: "superResolution", factor: factor)
                    }
                    note = "The super-resolution model is not available on this Mac."
                } catch {
                    note = "Super resolution failed: \(error.localizedDescription)"
                }
            } else {
                note = "Super resolution needs macOS 26."
            }
            guard let result = resample(image, factor: Double(factor)) else { Output.fail("Could not enlarge the image.") }
            finish(result, out: out, engine: "resample", factor: factor, note: note)
        }
    }

    private static func finish(_ image: CGImage, out: String, engine: String, factor: Int, note: String = "") -> Never {
        guard writePNG(image, to: out, scale: 1) else { Output.fail("Could not write \(out).") }
        Output.success(["path": out, "width": image.width, "height": image.height, "engine": engine, "scale": factor, "note": note])
    }

    static func resample(_ image: CGImage, factor: Double) -> CGImage? {
        let source = CIImage(cgImage: image)
        var scaled = source.applyingFilter("CILanczosScaleTransform", parameters: [kCIInputScaleKey: factor, kCIInputAspectRatioKey: 1.0])
        if factor > 1 { scaled = scaled.applyingFilter("CISharpenLuminance", parameters: [kCIInputSharpnessKey: 0.3]) }
        let extent = CGRect(x: 0, y: 0, width: (Double(image.width) * factor).rounded(), height: (Double(image.height) * factor).rounded())
        return CIContext().createCGImage(scaled, from: extent)
    }

    /// Apple's scaler offers fixed factors (4x on current Macs). A smaller request runs the nearest
    /// supported factor above it and is then resampled down, which keeps the added detail.
    @available(macOS 26.0, *)
    static func superResolution(_ image: CGImage, factor: Int, allowDownload: Bool) async throws -> CGImage? {
        let supported = VTSuperResolutionScalerConfiguration.supportedScaleFactors.sorted()
        guard VTSuperResolutionScalerConfiguration.isSupported,
              let modelFactor = supported.first(where: { $0 >= factor }) ?? supported.last,
              let config = VTSuperResolutionScalerConfiguration(
                frameWidth: image.width, frameHeight: image.height, scaleFactor: modelFactor,
                inputType: .image, usePrecomputedFlow: false, qualityPrioritization: .normal, revision: .revision1)
        else { return nil }

        if config.configurationModelStatus != .ready {
            guard allowDownload else { return nil }
            try await config.downloadConfigurationModel()
            guard config.configurationModelStatus == .ready else { return nil }
        }

        let processor = VTFrameProcessor()
        try processor.startSession(configuration: config)
        defer { processor.endSession() }

        guard let source = makeBuffer(width: image.width, height: image.height, attributes: config.sourcePixelBufferAttributes),
              let destination = makeBuffer(width: image.width * modelFactor, height: image.height * modelFactor, attributes: config.destinationPixelBufferAttributes)
        else { return nil }
        let context = CIContext()
        context.render(CIImage(cgImage: image), to: source)

        guard let sourceFrame = VTFrameProcessorFrame(buffer: source, presentationTimeStamp: .zero),
              let destinationFrame = VTFrameProcessorFrame(buffer: destination, presentationTimeStamp: .zero),
              let parameters = VTSuperResolutionScalerParameters(
                sourceFrame: sourceFrame, previousFrame: nil, previousOutputFrame: nil, opticalFlow: nil,
                submissionMode: .random, destinationFrame: destinationFrame)
        else { return nil }
        try await processor.process(parameters: parameters)
        let output = CIImage(cvPixelBuffer: destination)
        guard let enlarged = context.createCGImage(output, from: output.extent) else { return nil }
        return modelFactor == factor ? enlarged : resample(enlarged, factor: Double(factor) / Double(modelFactor))
    }

    private static func makeBuffer(width: Int, height: Int, attributes: [String: Any]) -> CVPixelBuffer? {
        var format: OSType = kCVPixelFormatType_32BGRA
        if let value = attributes[kCVPixelBufferPixelFormatTypeKey as String] {
            if let number = value as? NSNumber { format = number.uint32Value }
            else if let list = value as? [NSNumber], let first = list.first { format = first.uint32Value }
        }
        var attrs = attributes
        attrs[kCVPixelBufferPixelFormatTypeKey as String] = format
        attrs[kCVPixelBufferIOSurfacePropertiesKey as String] = attrs[kCVPixelBufferIOSurfacePropertiesKey as String] ?? [String: Any]()
        var buffer: CVPixelBuffer?
        let status = CVPixelBufferCreate(kCFAllocatorDefault, width, height, format, attrs as CFDictionary, &buffer)
        return status == kCVReturnSuccess ? buffer : nil
    }
}
