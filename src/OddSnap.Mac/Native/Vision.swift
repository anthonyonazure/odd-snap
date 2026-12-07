import AppKit
import CoreImage
import CoreImage.CIFilterBuiltins
import Vision

/// Text recognition and sticker cut-outs, both with Apple's on-device Vision framework: nothing
/// leaves the Mac.
enum VisionCommands {
    /// Recognises text in an image. --languages is an optional comma list (en-US,de-DE); without it
    /// Vision detects the language.
    static func ocr(_ options: Options) -> Never {
        let input = options.required("in")
        guard let image = loadImage(input) else { Output.fail("Could not read \(input).") }
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.usesLanguageCorrection = true
        if let languages = options.string("languages")?.split(separator: ",").map(String.init), !languages.isEmpty {
            request.recognitionLanguages = languages
        } else {
            request.automaticallyDetectsLanguage = true
        }
        let handler = VNImageRequestHandler(cgImage: image, options: [:])
        do {
            try handler.perform([request])
        } catch {
            Output.fail("Text recognition failed: \(error.localizedDescription)")
        }
        let observations = (request.results ?? []).sorted { a, b in
            // Top to bottom, then left to right (Vision's y grows upwards).
            abs(a.boundingBox.midY - b.boundingBox.midY) > 0.01 ? a.boundingBox.midY > b.boundingBox.midY : a.boundingBox.minX < b.boundingBox.minX
        }
        let lines = observations.compactMap { $0.topCandidates(1).first?.string }
        Output.success(["text": lines.joined(separator: "\n"), "lines": lines.count])
    }

    /// Finds QR codes and barcodes, for OddSnap's scan mode.
    static func barcodes(_ options: Options) -> Never {
        let input = options.required("in")
        guard let image = loadImage(input) else { Output.fail("Could not read \(input).") }
        let request = VNDetectBarcodesRequest()
        do {
            try VNImageRequestHandler(cgImage: image, options: [:]).perform([request])
        } catch {
            Output.fail("Code scanning failed: \(error.localizedDescription)")
        }
        let codes = (request.results ?? []).compactMap { observation -> [String: Any]? in
            guard let payload = observation.payloadStringValue else { return nil }
            return ["text": payload, "format": observation.symbology.rawValue]
        }
        Output.success(["codes": codes])
    }

    /// Lifts the main subject out of an image onto a transparent background (a sticker), with an
    /// optional white outline (--stroke) and soft shadow (--shadow), as the Windows sticker does.
    /// --whole skips the cut-out and makes a rounded sticker of the whole picture instead, for
    /// pictures with no single subject (a landscape, a page of text).
    static func subject(_ options: Options) -> Never {
        let input = options.required("in")
        let out = options.required("out")
        guard let image = loadImage(input) else { Output.fail("Could not read \(input).") }
        if options.flag("whole") {
            var sticker = rounded(CIImage(cgImage: image))
            if options.flag("stroke") { sticker = addStroke(sticker) }
            if options.flag("shadow") { sticker = addShadow(sticker) }
            finish(sticker, out: out, options: options, whole: true)
        }
        do {
            // A selection often catches a strip of window edge, which can stop Vision finding a
            // subject; if the whole picture yields nothing, try again with the edges trimmed.
            var found: (VNInstanceMaskObservation, VNImageRequestHandler)?
            for inset in [0.0, 0.06] {
                let dx = Double(image.width) * inset, dy = Double(image.height) * inset
                guard let candidate = inset == 0 ? image : image.cropping(to: CGRect(x: dx, y: dy, width: Double(image.width) - 2 * dx, height: Double(image.height) - 2 * dy)) else { continue }
                let request = VNGenerateForegroundInstanceMaskRequest()
                let handler = VNImageRequestHandler(cgImage: candidate, options: [:])
                try handler.perform([request])
                if let result = request.results?.first, !result.allInstances.isEmpty {
                    found = (result, handler)
                    break
                }
            }
            guard let (result, handler) = found else {
                Output.fail("No subject was found in the picture. Select one clear object, such as a person, a pet or a product.", code: "no-subject")
            }
            let buffer = try result.generateMaskedImage(ofInstances: result.allInstances, from: handler, croppedToInstancesExtent: true)
            var sticker = CIImage(cvPixelBuffer: buffer)
            if options.flag("stroke") { sticker = addStroke(sticker) }
            if options.flag("shadow") { sticker = addShadow(sticker) }
            finish(sticker, out: out, options: options, whole: false)
        } catch {
            Output.fail("Sticker cut-out failed: \(error.localizedDescription)")
        }
    }

    private static func finish(_ sticker: CIImage, out: String, options: Options, whole: Bool) -> Never {
        let context = CIContext()
        guard let cg = context.createCGImage(sticker, from: sticker.extent, format: .RGBA8, colorSpace: CGColorSpace(name: CGColorSpace.sRGB)) else {
            Output.fail("Could not draw the sticker.")
        }
        guard writePNG(cg, to: out, scale: options.double("scale") ?? 1) else { Output.fail("Could not write \(out).") }
        Output.success(["path": out, "width": cg.width, "height": cg.height, "whole": whole])
    }

    /// The whole picture with rounded corners, so the outline and shadow follow a card shape.
    private static func rounded(_ image: CIImage) -> CIImage {
        let extent = image.extent
        let radius = max(8, min(extent.width, extent.height) / 14)
        let mask = CIFilter.roundedRectangleGenerator()
        mask.extent = extent
        mask.radius = Float(radius)
        mask.color = .white
        guard let shape = mask.outputImage else { return image }
        return image.applyingFilter("CIBlendWithAlphaMask", parameters: [
            kCIInputBackgroundImageKey: CIImage.empty(), kCIInputMaskImageKey: shape])
            .cropped(to: extent)
    }

    private static func addStroke(_ image: CIImage) -> CIImage {
        let radius = max(3, min(image.extent.width, image.extent.height) / 60)
        let padded = image.transformed(by: CGAffineTransform(translationX: radius * 2, y: radius * 2))
        let alpha = padded.applyingFilter("CIColorMatrix", parameters: [
            "inputRVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputGVector": CIVector(x: 0, y: 0, z: 0, w: 0),
            "inputBVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputAVector": CIVector(x: 0, y: 0, z: 0, w: 1),
            "inputBiasVector": CIVector(x: 1, y: 1, z: 1, w: 0)])
        let grown = alpha.applyingFilter("CIMorphologyMaximum", parameters: [kCIInputRadiusKey: radius])
        return padded.composited(over: grown).cropped(to: padded.extent.insetBy(dx: -radius * 2, dy: -radius * 2))
    }

    private static func addShadow(_ image: CIImage) -> CIImage {
        let blur = max(4, min(image.extent.width, image.extent.height) / 40)
        let shadow = image.applyingFilter("CIColorMatrix", parameters: [
            "inputRVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputGVector": CIVector(x: 0, y: 0, z: 0, w: 0),
            "inputBVector": CIVector(x: 0, y: 0, z: 0, w: 0), "inputAVector": CIVector(x: 0, y: 0, z: 0, w: 0.45)])
            .applyingGaussianBlur(sigma: blur)
            .transformed(by: CGAffineTransform(translationX: 0, y: -blur / 2))
        let extent = image.extent.insetBy(dx: -blur * 3, dy: -blur * 3)
        return image.composited(over: shadow).cropped(to: extent)
    }
}
