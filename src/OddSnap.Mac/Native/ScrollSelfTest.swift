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
        let alike = ScrollMovement.measure(from: view(stripes, top: 0, height: height), to: view(stripes, top: 140, height: height))
        check(!alike.sure, "look-alike rows are never sure (got \(alike))")
        let blank = ScrollThumb(rows: height, pixels: [UInt8](repeating: 240, count: height * ScrollThumb.columns), pointsPerRow: 4)
        check(!ScrollMovement.measure(from: blank, to: blank).sure, "a blank view is never sure")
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
        check(tried == ["gesture+", "gesture+", "gesture+", "gesture+", "precise+", "lines+"],
              "at the end of a page: one more swipe, then plain steps and wheel clicks, then stop (got \(tried))")

        // Nothing moves from the start: every way, both directions, then give up.
        plan = ScrollPlan()
        tried = []
        going = true
        while going && tried.count < 20 { going = step(.ignored) }
        check(tried == ["gesture+", "gesture+", "gesture-", "precise+", "precise-", "lines+", "lines-"],
              "when nothing ever moves, every way is tried both ways once (got \(tried))")

        // The MacBook Pro on 14 December: three swipes, a nudge and then nothing; plain steps next.
        plan = ScrollPlan()
        tried = []
        _ = step(.nudged)
        _ = step(.ignored)
        _ = step(.ignored)
        check(tried == ["gesture+", "gesture+", "gesture-"] && plan.kind == .precise && plan.forward,
              "after swipes that do nothing, plain steps are tried (got \(tried), then \(plan.kind) \(plan.forward))")
        _ = step(.moved)
        _ = step(.moved)
        check(plan.kind == .precise && plan.forward, "a way that works is kept")

        // A tool turns plain steps around: the step goes backwards, so that way turns and goes on.
        plan = ScrollPlan(first: .precise)
        check(plan.record(.backwards) && plan.kind == .precise && !plan.forward, "a step that went backwards turns that way around")
        check(plan.record(.moved) && !plan.forward, "and keeps going the turned way")

        // One swipe let go by in the middle of a page does not end the capture.
        plan = ScrollPlan()
        check(plan.record(.moved) && plan.record(.ignored) && plan.kind == .gesture && plan.record(.moved),
              "a single ignored swipe is retried and the capture goes on")
    }
}
