import Foundation
import NaturalLanguage
#if canImport(Translation)
import Translation
#endif

/// Translation with Apple's on-device engine (macOS 26 and later). The text arrives in a UTF-8
/// file (--in), because standard input belongs to the lifeline. Language packs are downloaded by macOS itself (System Settings, General, Language &
/// Region, Translation Languages); a pair that is not installed is reported, never fetched here.
enum TranslateCommand {
    static func translate(_ options: Options) -> Never {
        let target = options.required("to")
        let sourceOption = options.string("from") ?? "auto"
        let input = options.required("in")
        guard let text = try? String(contentsOfFile: input, encoding: .utf8) else { Output.fail("Could not read \(input).") }
        guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { Output.fail("There is no text to translate.") }
        let source = sourceOption == "auto" ? detect(text) : sourceOption
        guard let source else { Output.fail("Could not tell which language the text is in. Choose it in Translate from.") }
        if source == target { Output.success(["text": text, "from": source, "to": target]) }

        #if canImport(Translation)
        if #available(macOS 26.0, *) {
            runAsync {
                let from = Locale.Language(identifier: source)
                let to = Locale.Language(identifier: target)
                let status = await LanguageAvailability().status(from: from, to: to)
                switch status {
                case .installed:
                    break
                case .supported:
                    Output.fail("The \(source) to \(target) language pack is not downloaded. Add both languages in System Settings, General, Language & Region, Translation Languages.")
                default:
                    Output.fail("Apple's translation does not support \(source) to \(target).")
                }
                do {
                    let session = TranslationSession(installedSource: from, target: to)
                    let response = try await session.translate(text)
                    Output.success(["text": response.targetText, "from": source, "to": target])
                } catch {
                    Output.fail("Translation failed: \(error.localizedDescription)")
                }
            }
        }
        #endif
        Output.fail("On-device translation needs macOS 26 or later.")
    }

    /// The languages Apple's translation supports, and which pairs with English are installed.
    static func languages() -> Never {
        #if canImport(Translation)
        if #available(macOS 26.0, *) {
            runAsync {
                let availability = LanguageAvailability()
                let supported = await availability.supportedLanguages
                var installed: [String] = []
                let english = Locale.Language(identifier: "en")
                for language in supported where language.minimalIdentifier != "en" {
                    if await availability.status(from: language, to: english) == .installed {
                        installed.append(language.minimalIdentifier)
                    }
                }
                Output.success(["supported": supported.map(\.minimalIdentifier).sorted(), "installedWithEnglish": installed.sorted()])
            }
        }
        #endif
        Output.success(["supported": [String](), "installedWithEnglish": [String](), "note": "needs macOS 26"])
    }

    static func detect(_ text: String) -> String? {
        let recognizer = NLLanguageRecognizer()
        recognizer.processString(text)
        return recognizer.dominantLanguage?.rawValue
    }
}
