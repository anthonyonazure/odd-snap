import Foundation

/// `oddsnap-native translate-selftest`: checks how recognized text is prepared for translation,
/// without a screen, a language pack or any permission. The first case is the one seen on the test
/// Air: a Spanish sentence wrapped after "nueve de la" was translated as "nine o'clock. Tomorrow".
/// The mixed-language case relies on Apple's language detection, which needs no download.
enum TranslateSelfTest {
    private static var passed = 0
    private static var failures: [String] = []

    static func run() -> Never {
        joining()
        keeping()
        languages()
        if failures.isEmpty {
            Output.success(["passed": passed])
        }
        Output.fail("\(failures.count) failed, \(passed) passed: " + failures.joined(separator: "; "))
    }

    private static func expect(_ input: String, _ expected: String, _ name: String) {
        let actual = TranslateCommand.unwrap(input)
        if actual == expected { passed += 1 } else { failures.append("\(name): got \(actual.debugDescription)") }
    }

    /// Lines the page wrapped in the middle of a sentence become one line.
    private static func joining() {
        expect("Buenos días. La biblioteca abre a las nueve de la\nmañana y cierra a las ocho de la noche.\nPor favor, devuelva los libros antes del viernes.",
               "Buenos días. La biblioteca abre a las nueve de la mañana y cierra a las ocho de la noche.\nPor favor, devuelva los libros antes del viernes.",
               "wrapped sentence")
        expect("we walked along the\nold river path and\nthen went home.", "we walked along the old river path and then went home.", "sentence over three lines")
        expect("Bitte geben Sie die Bücher bis\nzum Freitag zurück.", "Bitte geben Sie die Bücher bis zum Freitag zurück.", "German wrap before a small letter")
        expect("first we packed the bags,\nthen we left.", "first we packed the bags, then we left.", "a comma carries on")
        expect("spaces at the end   \n   and at the start", "spaces at the end and at the start", "spaces around the join")
        expect("Привет, как у тебя\nдела?", "Привет, как у тебя дела?", "Cyrillic small letter")
    }

    /// Real line breaks stay: sentence ends, headings, lists, menus and paragraph gaps.
    private static func keeping() {
        expect("It ends here.\nand this is new", "It ends here.\nand this is new", "full stop")
        expect("Really?\nyes", "Really?\nyes", "question mark")
        expect("He said \"stop.\"\nthen left", "He said \"stop.\"\nthen left", "full stop inside quotes")
        expect("Shopping list for the week:\nmilk\neggs", "Shopping list for the week:\nmilk\neggs", "colon ends the heading, short items stay")
        expect("Home\nSearch\nMessages\nSettings", "Home\nSearch\nMessages\nSettings", "menu entries")
        expect("home\nsearch\nsettings", "home\nsearch\nsettings", "small-letter menu entries")
        expect("Items\n- milk\n• eggs", "Items\n- milk\n• eggs", "list marks")
        expect("a paragraph\n\nanother one", "a paragraph\n\nanother one", "blank line between paragraphs")
        expect("page\n42 rows", "page\n42 rows", "a line starting with a number")
        // The known limit: a wrap just before a capital (a name, a German noun) or a number is
        // left split, because a capital is also how a heading or a new item starts.
        expect("Wir treffen uns am kommenden\nFreitag im Park.", "Wir treffen uns am kommenden\nFreitag im Park.", "wrap before a capital stays split")
        expect("東京は\n大きい", "東京は\n大きい", "scripts without small letters")
        expect("", "", "no text")
        expect("one line", "one line", "a single line")
    }

    /// Runs of one language are found first, so a wrap is joined inside its own language only.
    private static func languages() {
        let text = "The library has posted a notice for its visitors today.\nLa biblioteca abre a las nueve de la\nmañana y cierra a las ocho de la noche."
        let parts = TranslateCommand.runs(text)
        let ok = parts.count == 2
            && parts[0].language == "en"
            && parts[1].language == "es"
            && TranslateCommand.unwrap(parts[1].text) == "La biblioteca abre a las nueve de la mañana y cierra a las ocho de la noche."
        if ok { passed += 1 } else { failures.append("mixed languages: got \(parts)") }
    }
}
