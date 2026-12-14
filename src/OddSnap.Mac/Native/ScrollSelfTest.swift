import Foundation

/// `oddsnap-native scroll-selftest`: checks how scrolling capture measures each step and what it
/// tries next, on made-up pages, without a screen or any permission. Every way the capture has failed
/// on a real Mac is here: steps Edge let go by, a bounce past the end of a page, a tool that turned
/// the scrolling around, and pages of look-alike rows that must never steer it.
enum ScrollSelfTest {
    private static var passed = 0
    private static var failures: [String] = []

    static func run() -> Never {
        measuring()
        judging()
        planning()
        if failures.isEmpty {
            Output.success(["passed": passed])
        }
        Output.fail("\(failures.count) failed, \(passed) passed: " + failures.joined(separator: "; "))
    }

    private static func check(_ ok: Bool, _ name: String) {
        if ok { passed += 1 } else { failures.append(name) }
    }

    // MARK: Measuring

    /// A long page whose rows all differ, like text and pictures do.
    private static func page(rows: Int, seed: UInt64) -> [[UInt8]] {
        var state = seed
        func next() -> UInt8 {
            state = state &* 6364136223846793005 &+ 1442695040888963407
            return UInt8(truncatingIfNeeded: state >> 56)
        }
        var page: [[UInt8]] = []
        var row = (0..<ScrollThumb.columns).map { _ in next() }
        for _ in 0..<rows {
            // Neighbouring rows look alike, as on a real page, but drift apart.
            row = row.map { value in UInt8(clamping: Int(value) + Int(next() % 9) - 4) }
            if next() % 7 == 0 { row = (0..<ScrollThumb.columns).map { _ in next() } }
            page.append(row)
        }
        return page
    }

    /// The view of `page` showing `height` rows from `top`.
    private static func view(_ page: [[UInt8]], top: Int, height: Int) -> ScrollThumb {
        ScrollThumb(rows: height, pixels: Array(page[top..<(top + height)].joined()), pointsPerRow: 4)
    }

    private static func measuring() {
        let page = page(rows: 1200, seed: 7)
        let height = 200
        let start = view(page, top: 300, height: height)
        let down = ScrollMovement.measure(from: start, to: view(page, top: 300 + 140, height: height))
        check(down.sure && down.points == 140 * 4, "a step down of 560 points is measured (got \(down))")
        let up = ScrollMovement.measure(from: start, to: view(page, top: 300 - 60, height: height))
        check(up.sure && up.points == -60 * 4, "a step up is measured as negative (got \(up))")
        let bounce = ScrollMovement.measure(from: start, to: view(page, top: 302, height: height))
        check(bounce.sure && bounce.points == 8, "a bounce of a few points is measured (got \(bounce))")
        let still = ScrollMovement.measure(from: start, to: start)
        check(still.sure && still.points == 0, "an unmoved view measures zero (got \(still))")

        // Look-alike rows repeat every 10 rows: every tenth shift matches, so nothing is sure.
        let pattern = page.prefix(10)
        let stripes = Array(repeating: Array(pattern), count: 120).flatMap { $0 }
        let alike = ScrollMovement.measure(from: view(stripes, top: 0, height: height), to: view(stripes, top: 143, height: height))
        check(!alike.sure, "look-alike rows are never sure (got \(alike))")
        let blank = ScrollThumb(rows: height, pixels: [UInt8](repeating: 240, count: height * ScrollThumb.columns), pointsPerRow: 4)
        let empty = ScrollMovement.measure(from: blank, to: blank)
        check(empty.points == 0, "a blank view that did not change measures no movement (got \(empty))")

        // A fixed menu down the left and a sticky header stay put while the rows beside them scroll
        // (the test page that fooled the first version into reading 560 points as a nudge).
        func framed(top: Int) -> ScrollThumb {
            var pixels: [UInt8] = []
            for r in 0..<height {
                for c in 0..<ScrollThumb.columns {
                    if r < 20 { pixels.append(40) } else if c < 30 { pixels.append(UInt8(200 + (r / 12) % 2 * 20)) } else { pixels.append(page[top + r][c]) }
                }
            }
            return ScrollThumb(rows: height, pixels: pixels, pointsPerRow: 4)
        }
        let menu = ScrollMovement.measure(from: framed(top: 300), to: framed(top: 440))
        check(menu.sure && menu.points == 140 * 4, "still menu and header beside the page do not hide a step (got \(menu))")
        let menuStill = ScrollMovement.measure(from: framed(top: 300), to: framed(top: 300))
        check(menuStill.points == 0, "and an unmoved framed page measures zero (got \(menuStill))")

        // Mostly white, with shaded bands every 30 rows and a short line of text in each: background
        // lines up at nearly any distance, so only the rows that show something may decide.
        var sparse: [[UInt8]] = []
        for r in 0..<1200 {
            let shade: UInt8 = (r / 30) % 2 == 0 ? 252 : 244
            var row = [UInt8](repeating: shade, count: ScrollThumb.columns)
            if r % 30 >= 12 && r % 30 < 18 {
                let length = 10 + (r / 30 * 37) % 60
                for c in 4..<(4 + length) { row[c] = UInt8(40 + (c * 13 + r) % 60) }
            }
            sparse.append(row)
        }
        let text = ScrollMovement.measure(from: view(sparse, top: 300, height: height), to: view(sparse, top: 445, height: height))
        check(text.sure && text.points == 145 * 4, "a mostly white page with sparse text is measured by its text (got \(text))")
    }

    // MARK: Judging

    private static func judging() {
        let asked = 1000.0
        func judge(_ points: Double, sure: Bool = true, unchanged: Bool = false) -> ScrollStepResult {
            ScrollStepResult.judge(unchanged: unchanged, movement: ScrollMovement(points: points, sure: sure), asked: asked)
        }
        check(judge(0, unchanged: true) == .ignored, "an unchanged view is an ignored step")
        check(judge(950) == .moved, "most of the step is a move")
        check(judge(250) == .moved, "a quarter of the step is still a move")
        check(judge(4.5) == .nudged, "4.5 points down is a nudge, not a move (the MacBook Pro's 14 December capture)")
        check(judge(-6) == .bounced, "a few points up is a bounce")
        check(judge(-700) == .backwards, "most of a step up is backwards")
        check(judge(-700, sure: false) == .unclear, "an unsure distance never turns the capture around")
        check(judge(950, sure: false).madeProgress, "an unsure change is kept, as before")
        check(!judge(4.5).madeProgress && !judge(-6).madeProgress, "nudges and bounces do not count as progress")
        let misread = ScrollStepResult.judge(unchanged: false, movement: ScrollMovement(points: -1, sure: true, changedInPlace: 9), asked: asked, exact: true)
        check(misread == .unclear && misread.madeProgress,
              "a plain step that changed the view but measures as no move was misread (a notification over the page): kept")
        let beside = ScrollStepResult.judge(unchanged: false, movement: ScrollMovement(points: 0, sure: true, changedInPlace: 0.1), asked: asked, exact: true)
        check(beside == .bounced && !beside.madeProgress,
              "a plain step after which the view is the same in place did not move it (the pointer beside the panel that scrolls)")
        let turned = ScrollStepResult.judge(unchanged: false, movement: ScrollMovement(points: 300, sure: false), asked: asked, trusted: false)
        check(turned == .doubtful && !turned.madeProgress,
              "an unmeasured change after scrolling the other way is not kept: at the bottom it was a step back up")
    }

    // MARK: Planning

    private static func planning() {
        // A page that scrolls, then ends: the same swipe once more, then each other way once.
        var plan = ScrollPlan()
        var tried: [String] = []
        func step(_ result: ScrollStepResult) -> Bool {
            tried.append(plan.kind.rawValue + (plan.forward ? "+" : "-"))
            return plan.record(result)
        }
        _ = step(.moved)
        _ = step(.moved)
        var going = true
        while going && tried.count < 20 { going = step(.bounced) }
        check(tried == ["precise+", "precise+", "precise+", "precise+", "gesture+", "lines+"],
              "at the end of a page: one more plain step, then a swipe and wheel clicks, then stop (got \(tried))")

        // At the bottom of a list of look-alike rows: forward does nothing, the other way changes the
        // view without a clear measure. Nothing is kept and every way gets its try, then it stops.
        plan = ScrollPlan()
        tried = []
        going = true
        while going && tried.count < 20 { going = step(plan.forward ? .ignored : .doubtful) }
        check(tried == ["precise+", "precise+", "gesture+", "lines+", "precise-"],
              "at the bottom of a list, every way forward, one step the other way, then it stops (got \(tried))")

        // Nothing moves from the start: every way, both directions, then give up.
        plan = ScrollPlan()
        tried = []
        going = true
        while going && tried.count < 20 { going = step(.ignored) }
        check(tried == ["precise+", "precise+", "gesture+", "lines+", "precise-"],
              "when nothing ever moves, every way forward and one the other way are tried (got \(tried))")

        // At the bottom of a page with rows that can be measured: the step back clearly goes up. Stop.
        plan = ScrollPlan()
        for _ in 0..<4 { _ = plan.record(.ignored) }
        check(!plan.forward && !plan.record(.backwards) && plan.stopReason == "the page was already at its end",
              "a clear step back up at the start means the page was at its end (got \(plan.stopReason))")

        // A tool turns plain steps around at the top of a page: the step the other way moves it down.
        plan = ScrollPlan()
        for _ in 0..<4 { _ = plan.record(.ignored) }
        check(plan.record(.moved) && plan.kind == .precise && !plan.forward && plan.record(.moved),
              "the step the other way that moves the page down is kept, and goes on")

        // The MacBook Pro on 14 December, which scrolled with swipes only: a nudge, then nothing.
        // Starting from swipes, plain steps come next.
        plan = ScrollPlan(first: .gesture)
        tried = []
        _ = step(.nudged)
        _ = step(.ignored)
        check(tried == ["gesture+", "gesture+"] && plan.kind == .precise && plan.forward,
              "after swipes that do nothing, plain steps are tried (got \(tried), then \(plan.kind) \(plan.forward))")
        _ = step(.moved)
        _ = step(.moved)
        check(plan.kind == .precise && plan.forward, "a way that works is kept")

        // A tool turns plain steps around: the step goes backwards, so that way turns and goes on.
        plan = ScrollPlan()
        check(plan.record(.backwards) && plan.kind == .precise && !plan.forward, "a step that went backwards turns that way around")
        check(plan.record(.moved) && !plan.forward, "and keeps going the turned way")

        // A page of look-alike rows: every step unclear, then the end. Nothing is turned around.
        plan = ScrollPlan()
        tried = []
        for _ in 0..<5 { _ = step(.unclear) }
        going = true
        while going && tried.count < 20 { going = step(.ignored) }
        check(!tried.contains(where: { $0.hasSuffix("-") }),
              "steps that changed the view, even unmeasured, mean the page moves: nothing is tried backwards (got \(tried))")

        // One swipe let go by in the middle of a page does not end the capture.
        plan = ScrollPlan()
        check(plan.record(.moved) && plan.record(.ignored) && plan.kind == .precise && plan.record(.moved),
              "a single step let go by is retried and the capture goes on")
    }
}
