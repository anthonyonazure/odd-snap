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
        // With "auto", each run of lines is translated from its own language, so a capture that
        // mixes languages (an English page quoting Spanish) translates the foreign part and keeps
        // the rest; one detection for the whole text would call it all English.
        let parts: [(language: String?, text: String)] = sourceOption == "auto" ? runs(text) : [(sourceOption, text)]
        guard parts.contains(where: { $0.language != nil }) else {
            Output.fail("Could not tell which language the text is in. Choose it in Translate from.")
        }
        let sources = Array(Set(parts.compactMap(\.language).filter { $0 != target })).sorted()
        if sources.isEmpty { Output.success(["text": text, "from": target, "to": target]) }

        #if canImport(Translation)
        if #available(macOS 26.0, *) {
            runAsync {
                let to = Locale.Language(identifier: target)
                var sessions: [String: TranslationSession] = [:]
                for source in sources {
                    let from = Locale.Language(identifier: source)
                    switch await LanguageAvailability().status(from: from, to: to) {
                    case .installed:
                        sessions[source] = TranslationSession(installedSource: from, target: to)
                    case .supported:
                        Output.fail("The \(source) to \(target) language pack is not downloaded. Add both languages in System Settings, General, Language & Region, Translation Languages.")
                    default:
                        Output.fail("Apple's translation does not support \(source) to \(target).")
                    }
                }
                do {
                    var translated: [String] = []
                    for part in parts {
                        if let language = part.language, let session = sessions[language] {
                            translated.append(try await session.translate(part.text).targetText)
                        } else {
                            translated.append(part.text)
                        }
                    }
                    Output.success(["text": translated.joined(separator: "\n"), "from": sources.joined(separator: ","), "to": target])
                } catch {
                    Output.fail("Translation failed: \(error.localizedDescription)")
                }
            }
        }
        #endif
        Output.fail("On-device translation needs macOS 26 or later.")
    }

    /// The text as runs of consecutive lines in one language. A line too short to judge (under
    /// three words) joins the run before it, or the next one at the start.
    static func runs(_ text: String) -> [(language: String?, text: String)] {
        var runs: [(language: String?, lines: [String])] = []
        for line in text.components(separatedBy: "\n") {
            let words = line.split(whereSeparator: \.isWhitespace).count
            let language = words >= 3 ? detect(line) : nil
            if let last = runs.last, language == nil || last.language == nil || language == last.language {
                runs[runs.count - 1] = (last.language ?? language, last.lines + [line])
            } else {
                runs.append((language, [line]))
            }
        }
        return runs.map { run in (run.language ?? detect(run.lines.joined(separator: " ")), run.lines.joined(separator: "\n")) }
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
