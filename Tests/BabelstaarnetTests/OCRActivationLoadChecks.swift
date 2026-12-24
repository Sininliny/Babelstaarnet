import AppKit
import CoreGraphics
import Foundation
@testable import BabelCore
@testable import BabelOCR
@testable import LanguageDanish

/// Moving the pointer while the recognizer is still loading.
///
/// Activation warms Vision and starts reading at the same moment, and every
/// pointer move replaces the scan before it. Those scans once blocked every
/// thread Swift concurrency has while the warm-up, holding Vision's own queue,
/// waited for one of them: nothing was ever recognized again.
@main
struct OCRActivationLoadChecks {
    static func main() {
        // A deadlock leaves no thread for a Swift task to report it from.
        DispatchQueue(label: "watchdog").asyncAfter(deadline: .now() + 40) {
            print("Recognition deadlocked while the pointer moved during warm-up")
            exit(1)
        }
        Task.detached {
            await run()
            print("OCR activation load checks passed")
            exit(0)
        }
        dispatchMain()
    }

    static func run() async {
        let service = OCRService(language: .danish)
        let scans = ProcessInfo.processInfo.activeProcessorCount * 2
        async let warmUp: Void = service.warmUp()
        var replaced: [Task<Void, Never>] = []
        for index in 0..<scans {
            let capture = page(seed: index)
            replaced.last?.cancel()
            replaced.append(Task {
                _ = try? await service.recognizeText(in: capture, focusPoint: focus)
            })
            try? await Task.sleep(for: .milliseconds(20))
        }
        replaced.last?.cancel()
        let result = try? await service.recognizeText(in: page(seed: scans), focusPoint: focus)
        precondition(
            result?.regions.contains { $0.sourceText.contains("dansk") } == true,
            "The scan the pointer rests on was not recognized"
        )
        await warmUp
        for task in replaced { await task.value }
    }

    static let focus = CGPoint(x: 320, y: 422)

    /// Danish text, with one changed pixel block so no scan is a cache hit.
    static func page(seed: Int) -> CapturedDisplay {
        let context = CGContext(
            data: nil, width: 620, height: 250, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue
        )!
        context.setFillColor(gray: 1, alpha: 1)
        context.fill(CGRect(x: 0, y: 0, width: 620, height: 250))
        context.setFillColor(gray: 0.5, alpha: 1)
        context.fill(CGRect(x: 4 + seed * 4, y: 4, width: 3, height: 3))
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
        ("Jeg lærer dansk hver dag." as NSString).draw(
            at: CGPoint(x: 20, y: 110),
            withAttributes: [.font: NSFont.systemFont(ofSize: 20), .foregroundColor: NSColor.black]
        )
        NSGraphicsContext.restoreGraphicsState()
        return CapturedDisplay(
            displayID: 1, image: context.makeImage()!,
            frame: CGRect(x: 200, y: 300, width: 620, height: 250),
            screenFrame: CGRect(x: 0, y: 0, width: 1_470, height: 956)
        )
    }
}
