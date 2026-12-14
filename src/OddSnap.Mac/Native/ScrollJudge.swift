import CoreGraphics
import Foundation

// Scrolling capture checks what every step really did instead of trusting it. Apps take posted
// scrolling differently: Edge sometimes acts on none of a synthetic trackpad swipe, bounces a few
// points at the end of a page, and mouse tools such as macArmyKnife turn, smooth or speed up some
// kinds of scroll event. So after each step the new frame is lined up with the last frame kept, the
// distance the page moved is measured, and the next step is chosen from that: a step that moved
// nothing is tried once more and then another way, a step that went backwards turns that way of
// scrolling around, and the capture ends only when every way moves nothing.

/// A small grey copy of a frame, used to measure how far the page moved between two frames.
struct ScrollThumb {
    static let columns = 96
    /// Columns at the right edge left out of the comparison: scroll bars appear there while scrolling.
    static let rightStrip = 6
    let rows: Int
    let pixels: [UInt8]
    /// How many points of the screen one row of the thumbnail covers.
    let pointsPerRow: Double

    init(_ image: CGImage, scale: Double) {
        // Every pixel row: a page that moved by a whole number of pixels then lines up exactly, where a
        // half-height copy blurred a move of five and a half Finder rows into its look-alike neighbours.
        let rows = max(16, image.height)
        var data = [UInt8](repeating: 0, count: Self.columns * rows)
        data.withUnsafeMutableBytes { buffer in
            if let ctx = CGContext(data: buffer.baseAddress, width: Self.columns, height: rows, bitsPerComponent: 8,
                                   bytesPerRow: Self.columns, space: CGColorSpaceCreateDeviceGray(),
                                   bitmapInfo: CGImageAlphaInfo.none.rawValue) {
                ctx.interpolationQuality = .medium
                ctx.draw(image, in: CGRect(x: 0, y: 0, width: Self.columns, height: rows))
            }
        }
        self.init(rows: rows, pixels: data, pointsPerRow: Double(image.height) / Double(rows) / max(1, scale))
    }

    init(rows: Int, pixels: [UInt8], pointsPerRow: Double) {
        self.rows = rows
        self.pixels = pixels
        self.pointsPerRow = pointsPerRow
    }
}

/// How far the page moved between two frames.
struct ScrollMovement: Equatable {
    /// Points the page moved down (its content went up the screen); negative when it moved up.
    let points: Double
    /// That distance explains the change clearly better than any other, so it can be acted on.
    let sure: Bool
    /// How much the part that scrolls differs between the frames in place (0 when identical): a view
    /// that changed only in a corner (a scroll bar appearing) stays low; a page that moved does not.
    var changedInPlace: Double = 0

    static func measure(from a: ScrollThumb, to b: ScrollThumb) -> ScrollMovement {
        guard a.rows == b.rows, a.rows >= 16, a.pixels.count == b.pixels.count else { return ScrollMovement(points: 0, sure: false) }
        let rows = a.rows
        let stride = ScrollThumb.columns
        return a.pixels.withUnsafeBufferPointer { pa in
            b.pixels.withUnsafeBufferPointer { pb in
                // Only the part that scrolls takes part, as when joining: columns that stay put in place
                // (a fixed menu beside the page, plain margins) would match at any distance, and so would
                // sticky bars at the top and bottom.
                var moving: [Int] = []
                for c in 0..<(stride - ScrollThumb.rightStrip) {
                    var total = 0
                    for r in 0..<rows { total += abs(Int(pa[r * stride + c]) - Int(pb[r * stride + c])) }
                    if Double(total) / Double(rows) > 1.0 { moving.append(c) }
                }
                // Nothing in the scrolling part changed (at most a blinking cursor or a spinner).
                guard moving.count >= 4 else { return ScrollMovement(points: 0, sure: true) }
                func unmovedRow(_ r: Int) -> Bool {
                    var total = 0
                    for c in moving { total += abs(Int(pa[r * stride + c]) - Int(pb[r * stride + c])) }
                    return Double(total) / Double(moving.count) < 2.0
                }
                var top = 0
                while top < rows / 3 && unmovedRow(top) { top += 1 }
                var bottom = 0
                while bottom < rows / 3 && unmovedRow(rows - 1 - bottom) { bottom += 1 }
                let start = top
                let end = rows - bottom
                let body = end - start
                guard body >= 16 else { return ScrollMovement(points: 0, sure: false) }

                // Rows that show nothing in the scrolling part (plain background) match each other at any
                // distance, so they are left out of every score, as when joining.
                func spread(_ p: UnsafeBufferPointer<UInt8>, _ r: Int) -> Int {
                    var low = 255
                    var high = 0
                    for c in moving {
                        let v = Int(p[r * stride + c])
                        low = min(low, v)
                        high = max(high, v)
                    }
                    return high - low
                }
                let showsA = (0..<rows).map { spread(pa, $0) > 12 }
                let showsB = (0..<rows).map { spread(pb, $0) > 12 }
                func rowDifference(_ ra: Int, _ rb: Int) -> Double {
                    var total = 0
                    for c in moving { total += abs(Int(pa[ra * stride + c]) - Int(pb[rb * stride + c])) }
                    return Double(total) / Double(moving.count)
                }

                let lowest = -body * 6 / 10
                let highest = body * 95 / 100
                let minimumOverlap = max(8, body / 8)
                var scores = [Double](repeating: .infinity, count: highest - lowest + 1)
                var bestScore = Double.infinity
                // Every row of a small frame; every fourth of a tall one, where a line of text spans many.
                let sampling = max(1, min(4, body / 400))
                for shift in lowest...highest {
                    // b's row r shows what a's row r + shift showed, both inside the scrolling body.
                    let first = max(start, start - shift)
                    let last = min(end, end - shift)
                    guard last - first >= minimumOverlap else { continue }
                    var total = 0.0
                    var count = 0
                    var r = first
                    while r < last {
                        if showsA[r + shift] || showsB[r] {
                            // Capped, so a video playing in place weighs no more than a few unmatched rows.
                            total += min(24, rowDifference(r + shift, r))
                            count += 1
                            // A shift that can no longer win is dropped early.
                            if count >= 24 && total / Double(count) > bestScore * 1.5 + 4 { break }
                        }
                        r += sampling
                    }
                    guard count >= 4 else { continue }
                    let score = total / Double(count)
                    scores[shift - lowest] = score
                    bestScore = min(bestScore, score)
                }
                var best = 0
                for i in scores.indices where scores[i] < scores[best] { best = i }
                guard scores[best].isFinite else { return ScrollMovement(points: 0, sure: false) }
                // Sure takes two things. Most rows that show something line up at this distance, and no
                // distance further away comes close: pages of look-alike rows line up at many distances,
                // and must never steer the capture.
                let shift = best + lowest
                var shown = 0
                var matched = 0
                var r = max(start, start - shift)
                while r < min(end, end - shift) {
                    if showsA[r + shift] || showsB[r] {
                        shown += 1
                        if rowDifference(r + shift, r) <= 6 { matched += 1 }
                    }
                    r += 1
                }
                let neighbourhood = max(4, body / 50)
                var rival = Double.infinity
                for i in scores.indices where abs(i - best) > neighbourhood { rival = min(rival, scores[i]) }
                let sure = shown >= 8 && Double(matched) >= Double(shown) * 0.5 && rival - scores[best] >= max(1.5, scores[best])
                let inPlace = scores[-lowest].isFinite ? scores[-lowest] : 24
                return ScrollMovement(points: Double(best + lowest) * a.pointsPerRow, sure: sure, changedInPlace: inPlace)
            }
        }
    }
}

/// What one scroll step did to the page.
enum ScrollStepResult: String {
    /// The page moved down by a good part of the step.
    case moved
    /// The page moved down a little and stayed: the last bit of a page, or the start of a bounce.
    case nudged
    /// Nothing on screen changed.
    case ignored
    /// The page moved a few points and came back, as it does past its end (elastic bounce).
    case bounced
    /// The page moved up: something turned this way of scrolling around.
    case backwards
    /// The view changed but the distance can't be told (look-alike rows, a video, a new page).
    case unclear
    /// The view changed after a step the other way round, and that way has not yet clearly moved the
    /// page down: at the bottom of a page it scrolls back up, so nothing is kept.
    case doubtful

    /// A step moves on only when it moved the page by at least this share of what it asked for.
    static let progressShare = 0.2

    /// `exact` is for steps that move a page by just what they send (plain steps do, in every app
    /// tried): when such a step changed the view, a small measured move is taken for a misreading
    /// (a notification over the page lines up with itself and pulls the measure towards no move), so
    /// the frame is kept as unclear and expected to sit a full step down.
    static func judge(unchanged: Bool, movement: ScrollMovement, asked: Double, trusted: Bool = true, exact: Bool = false) -> ScrollStepResult {
        if unchanged { return .ignored }
        guard movement.sure else { return trusted ? .unclear : .doubtful }
        if movement.points >= asked * progressShare { return .moved }
        if movement.points <= -asked * progressShare { return .backwards }
        // Only when the view really changed throughout: one that is the same in place except a corner
        // did not move (the pointer beside the part that scrolls, a scroll bar appearing).
        if exact && trusted && movement.changedInPlace >= 3 { return .unclear }
        return movement.points >= 2 ? .nudged : .bounced
    }

    /// The step brought new page into view, so the frame is kept and the capture goes on.
    var madeProgress: Bool { self == .moved || self == .unclear }
}

/// Chooses how each step scrolls from what the steps so far did.
struct ScrollPlan {
    /// The ways OddSnap can scroll, in the order it tries them.
    enum Kind: String, CaseIterable {
        /// Plain pixel steps, as a smooth-scrolling mouse sends, posted past mouse tools. Apps move
        /// exactly as far as asked (Edge: 637 of 636 points, every step).
        case precise
        /// A trackpad swipe (began, changed, ended). Edge acts on all, part or none of a synthetic
        /// swipe and sometimes keeps going after it, so swipes come second.
        case gesture
        /// Mouse wheel clicks, posted past mouse tools.
        case lines
    }

    private(set) var kind: Kind
    /// Ways of scrolling that run the other way round on this Mac (a tool or setting turns them).
    private(set) var reversed: Set<Kind> = []
    private var turns: [Kind: Int] = [:]
    /// Ways tried since the page last moved, as kind and direction, that moved nothing.
    private var failed: [String] = []
    private var retried = false
    private(set) var everMoved = false
    /// Why the capture stopped, once `record` returned false.
    private(set) var stopReason = ""

    init(first: Kind = .precise) { kind = first }

    /// True when the current way scrolls down as first guessed; false when it is turned around.
    var forward: Bool { !reversed.contains(kind) }

    /// Takes in what the last step did. False means nothing is left to try: the page has ended, or
    /// nothing scrolls it.
    mutating func record(_ result: ScrollStepResult) -> Bool {
        switch result {
        case .moved, .unclear:
            // A change OddSnap could not measure still shows the page moving.
            everMoved = true
            failed.removeAll()
            retried = false
            return true
        case .backwards where !everMoved && !forward:
            // The one try the other way moved the page up: it was already at its end.
            stopReason = "the page was already at its end"
            return false
        case .backwards where turns[kind, default: 0] < 2:
            // It did scroll, the wrong way: the same way, turned around, goes down from here.
            turns[kind, default: 0] += 1
            reversed.formSymmetricDifference([kind])
            retried = false
            return true
        default:
            if !everMoved && !forward {
                // The try the other way did not clearly move the page down either.
                stopReason = "nothing moved the page down; it may already be at its end"
                return false
            }
            failed.append(key(kind, forward))
            // Edge now and then lets a whole swipe go by, so the same step is tried once more.
            if !retried {
                retried = true
                return true
            }
            retried = false
            // Then each other way, in its known direction.
            for candidate in Kind.allCases where !failed.contains(key(candidate, !reversed.contains(candidate))) {
                kind = candidate
                retried = true
                return true
            }
            // Until the page has moved at all, one step the other way: a tool may turn scrolling
            // around, and at the top of a page a step the wrong way moves nothing. It counts only if
            // it clearly moves the page down; at the bottom of a page it moves it up, and that ends it.
            if !everMoved, let first = Kind.allCases.first {
                kind = first
                reversed.insert(first)
                retried = true
                return true
            }
            stopReason = "every way of scrolling moved nothing"
            return false
        }
    }

    private func key(_ kind: Kind, _ down: Bool) -> String { kind.rawValue + (down ? "+" : "-") }
}
