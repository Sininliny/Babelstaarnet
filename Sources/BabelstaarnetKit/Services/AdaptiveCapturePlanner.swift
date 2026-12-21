import BabelCore
import CoreGraphics
import Foundation

struct CursorVelocity: Equatable, Sendable {
    var dx: CGFloat
    var dy: CGFloat

    static let zero = CursorVelocity(dx: 0, dy: 0)

    var speed: CGFloat {
        hypot(dx, dy)
    }
}

enum AdaptiveCapturePlanner {
    static func captureFrame(
        around cursor: CGPoint,
        on screenFrame: CGRect,
        estimatedTextHeight: CGFloat?,
        velocity: CursorVelocity,
        expansion: CGFloat = 1
    ) -> CGRect {
        let textHeight = min(max(estimatedTextHeight ?? 22, 8), 96)
        let baseWidth = min(max(620, textHeight * 18), 1_420)
        let baseHeight = min(max(250, textHeight * 7.5), 820)
        let speedGrowth = min(1 + velocity.speed / 2_800, 1.32)
        let width = min(
            baseWidth * speedGrowth * expansion,
            screenFrame.width
        )
        let height = min(
            baseHeight * min(speedGrowth, 1.18) * expansion,
            screenFrame.height
        )

        let lookAheadLimit = min(width * 0.18, velocity.speed * 0.12)
        let magnitude = max(velocity.speed, 1)
        let center = CGPoint(
            x: cursor.x + (velocity.dx / magnitude * lookAheadLimit),
            y: cursor.y + (velocity.dy / magnitude * lookAheadLimit)
        )

        let proposed = CGRect(
            x: center.x - width / 2,
            y: center.y - height / 2,
            width: width,
            height: height
        )
        return clamp(proposed, to: screenFrame)
    }

    /// The previous crop, while the pointer stays well inside it; otherwise
    /// the newly proposed one.
    ///
    /// A crop centred on the pointer moved with every scan, so its pixels and
    /// their hash were new each time and every move to the next line paid for
    /// a full Vision pass over text that had already been read. Holding the
    /// crop still lets an unchanged page hit the recognition cache, as on
    /// Windows. Any change in the pixels still misses it. A crop that has
    /// become much smaller than the text now calls for is not kept.
    static func stableFrame(
        previous: CGRect?,
        proposed: CGRect,
        cursor: CGPoint,
        on screenFrame: CGRect
    ) -> CGRect {
        guard let previous,
              screenFrame.contains(previous),
              previous.width >= proposed.width * 0.75,
              previous.height >= proposed.height * 0.75,
              previous.insetBy(dx: 80, dy: 40).contains(cursor) else {
            return proposed
        }
        return previous
    }

    static func sourceRect(
        for captureFrame: CGRect,
        on screenFrame: CGRect
    ) -> CGRect {
        CGRect(
            x: captureFrame.minX - screenFrame.minX,
            y: screenFrame.maxY - captureFrame.maxY,
            width: captureFrame.width,
            height: captureFrame.height
        )
    }

    static func shouldExpand(
        regions: [TextRegion],
        captureFrame: CGRect
    ) -> Bool {
        // Only a reading of one or two words is a reading that might have been
        // cut off by the crop, so the page behind a resting pointer answers
        // this on its third word rather than after being copied into one array.
        var words: [WordRegion] = []
        for region in regions {
            for word in region.words {
                guard words.count < 2 else {
                    return false
                }
                words.append(word)
            }
        }
        guard !words.isEmpty else {
            return true
        }

        let margin = max(
            12,
            words.map(\.frame.height).sorted()[
                words.count / 2
            ]
        )
        return words.contains {
            $0.frame.minX <= captureFrame.minX + margin
                || $0.frame.maxX >= captureFrame.maxX - margin
                || $0.frame.minY <= captureFrame.minY + margin
                || $0.frame.maxY >= captureFrame.maxY - margin
        }
    }

    static func estimatedTextHeight(
        from regions: [TextRegion],
        previous: CGFloat?
    ) -> CGFloat? {
        var heights: [CGFloat] = []
        for region in regions {
            for word in region.words {
                let height = word.frame.height
                if height >= 4, height <= 180 {
                    heights.append(height)
                }
            }
        }
        guard !heights.isEmpty else {
            return previous
        }
        heights.sort()
        let median = heights[heights.count / 2]
        guard let previous else {
            return median
        }
        return previous * 0.65 + median * 0.35
    }

    private static func clamp(
        _ rect: CGRect,
        to bounds: CGRect
    ) -> CGRect {
        let x = min(
            max(rect.minX, bounds.minX),
            bounds.maxX - rect.width
        )
        let y = min(
            max(rect.minY, bounds.minY),
            bounds.maxY - rect.height
        )
        return CGRect(
            x: x,
            y: y,
            width: rect.width,
            height: rect.height
        )
    }
}
