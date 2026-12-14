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
        let rows = max(16, image.height / 4)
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

    static func measure(from a: ScrollThumb, to b: ScrollThumb) -> ScrollMovement {
        guard a.rows == b.rows, a.rows >= 16, a.pixels.count == b.pixels.count else { return ScrollMovement(points: 0, sure: false) }
        let rows = a.rows
        let stride = ScrollThumb.columns
        let columns = stride - ScrollThumb.rightStrip
        let lowest = -rows * 6 / 10
        let highest = rows * 95 / 100
        let minimumOverlap = max(8, rows / 8)
        var scores = [Double](repeating: .infinity, count: highest - lowest + 1)
        a.pixels.withUnsafeBufferPointer { pa in
            b.pixels.withUnsafeBufferPointer { pb in
                for shift in lowest...highest {
                    // b's row r shows what a's row r + shift showed.
                    let first = max(0, -shift)
                    let end = min(rows, rows - shift)
                    guard end - first >= minimumOverlap else { continue }
                    var total = 0
                    var count = 0
                    var r = first
                    while r < end {
                        let ra = (r + shift) * stride
                        let rb = r * stride
                        for c in 0..<columns { total += abs(Int(pa[ra + c]) - Int(pb[rb + c])) }
                        count += 1
                        r += 2
                    }
                    scores[shift - lowest] = Double(total) / Double(count * columns)
                }
            }
        }
        var best = 0
        for i in scores.indices where scores[i] < scores[best] { best = i }
        guard scores[best].isFinite else { return ScrollMovement(points: 0, sure: false) }
        // Neighbouring shifts score almost as well as the best one; a rival is a shift further away.
        // Pages of look-alike rows or plain background match at many shifts, so nothing is sure there.
        let neighbourhood = max(4, rows / 50)
        var rival = Double.infinity
        for i in scores.indices where abs(i - best) > neighbourhood { rival = min(rival, scores[i]) }
        let sure = rival - scores[best] >= max(0.75, scores[best] * 0.25)
        return ScrollMovement(points: Double(best + lowest) * a.pointsPerRow, sure: sure)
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

    /// A step moves on only when it moved the page by at least this share of what it asked for.
    static let progressShare = 0.2

    static func judge(unchanged: Bool, movement: ScrollMovement, asked: Double) -> ScrollStepResult {
        if unchanged { return .ignored }
        guard movement.sure else { return .unclear }
        if movement.points >= asked * progressShare { return .moved }
        if movement.points <= -asked * progressShare { return .backwards }
        return movement.points >= 2 ? .nudged : .bounced
    }

    /// The step brought new page into view, so the frame is kept and the capture goes on.
    var madeProgress: Bool { self == .moved || self == .unclear }
}

/// Chooses how each step scrolls from what the steps so far did.
struct ScrollPlan {
    /// The ways OddSnap can scroll, in the order it tries them.
    enum Kind: String, CaseIterable {
        /// A trackpad swipe (began, changed, ended). Mouse tools leave touch gestures alone.
        case gesture
        /// Plain pixel steps, as a smooth-scrolling mouse sends.
        case precise
        /// Mouse wheel clicks.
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

    init(first: Kind = .gesture) { kind = first }

    /// True when the current way scrolls down as first guessed; false when it is turned around.
    var forward: Bool { !reversed.contains(kind) }

    /// Takes in what the last step did. False means nothing is left to try: the page has ended, or
    /// nothing scrolls it.
    mutating func record(_ result: ScrollStepResult) -> Bool {
        switch result {
        case .moved, .unclear:
            everMoved = everMoved || result == .moved
            failed.removeAll()
            retried = false
            return true
        case .backwards where turns[kind, default: 0] < 2:
            // It did scroll, the wrong way: the same way, turned around, goes down from here.
            turns[kind, default: 0] += 1
            reversed.formSymmetricDifference([kind])
            retried = false
            return true
        default:
            failed.append(key(kind, forward))
            // Edge now and then lets a whole swipe go by, so the same step is tried once more.
            if !retried {
                retried = true
                return true
            }
            retried = false
            // Then each other way, in its known direction. Until the page has moved at all, each
            // way is also tried turned around: at the top of a page a step the wrong way moves nothing.
            for candidate in Kind.allCases {
                let directions = everMoved ? [!reversed.contains(candidate)] : [!reversed.contains(candidate), reversed.contains(candidate)]
                for down in directions where !failed.contains(key(candidate, down)) {
                    kind = candidate
                    if down { reversed.remove(candidate) } else { reversed.insert(candidate) }
                    retried = true
                    return true
                }
            }
            return false
        }
    }

    private func key(_ kind: Kind, _ down: Bool) -> String { kind.rawValue + (down ? "+" : "-") }
}
