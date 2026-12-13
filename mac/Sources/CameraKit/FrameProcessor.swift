import CoreGraphics
import Foundation
import ImageIO

public enum PeakingSensitivity: String, CaseIterable, Sendable {
    case low = "Low", medium = "Medium", high = "High"

    /// Brightness steps (0-255) across about two pixels. Lower = more pixels highlighted.
    var threshold: Float {
        switch self {
        case .low: 70
        case .medium: 45
        case .high: 28
        }
    }
}

public struct SharpnessScore: Equatable, Sendable {
    public var current: Double
    public var best: Double
    public var ratio: Double { best > 0 ? current / best : 0 }
}

public struct LiveFrame: @unchecked Sendable {
    public let image: CGImage
    /// nil while the picture settles after a zoom or focus change.
    public let score: SharpnessScore?
}

/// Decodes live view JPEGs, measures sharpness and paints focus peaking.
/// Options may be changed from any thread; `process` runs on the camera thread.
public final class FrameProcessor: @unchecked Sendable {
    private struct Options {
        var zoom = 1
        var focus = CGPoint(x: 0.5, y: 0.5)
        var peaking = false
        var sensitivity = PeakingSensitivity.medium
        var inverted = false
        var settleUntil = Date.distantPast
        var generation = 0
    }

    private let lock = NSLock()
    private var options = Options()

    private var average: Double?
    private var best = 0.0
    private var spikes = 0
    private var seenGeneration = 0
    // The 5D Mark III overwrites the first 32 bytes of most live view JPEGs (nearly all
    // of them while magnified). The rest is intact, so a good frame's header is put back.
    private static let headerLength = 32
    private var goodHeader: Data?
    private var gray: [Float] = [], blurred: [Float] = [], edges: [Float] = []

    public init() {}

    private func change(_ body: (inout Options) -> Void) {
        lock.lock()
        body(&options)
        lock.unlock()
    }

    public func setPeaking(_ on: Bool, sensitivity: PeakingSensitivity) {
        change { $0.peaking = on; $0.sensitivity = sensitivity }
    }

    /// Shows the picture as a negative. Sharpness and peaking stay the same.
    public func setInverted(_ on: Bool) { change { $0.inverted = on } }

    public func setView(zoom: Int, focus: CGPoint) {
        change { $0.zoom = zoom; $0.focus = focus }
    }

    /// Forgets the best score. The camera sends a few garbled frames while it switches
    /// zoom or moves the focus frame, so scoring pauses for a second.
    public func resetScore() {
        change { $0.generation += 1; $0.settleUntil = Date().addingTimeInterval(1) }
    }

    func process(jpeg: Data) -> LiveFrame? {
        guard jpeg.count > Self.headerLength else { return nil }
        var data = jpeg
        if data.starts(with: [0xFF, 0xD8]) {
            goodHeader = data.prefix(Self.headerLength)
        } else if let goodHeader {
            data.replaceSubrange(0..<Self.headerLength, with: goodHeader)
        } else {
            return nil  // no good frame seen yet to repair this one with
        }
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let decoded = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        return process(image: decoded)
    }

    public func process(image: CGImage) -> LiveFrame? {
        lock.lock()
        let options = self.options
        lock.unlock()

        let w = image.width, h = image.height
        guard w > 8, h > 8,
              let space = image.colorSpace?.model == .rgb ? image.colorSpace : CGColorSpace(name: CGColorSpace.sRGB),
              let context = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                      space: space, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue),
              let raw = context.data else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        let pixels = raw.bindMemory(to: UInt8.self, capacity: w * h * 4)
        measureEdges(pixels, w, h)

        let magnified = w == Int(FrameGeometry.zoomBox.width) && h == Int(FrameGeometry.zoomBox.height)
        // Magnified frames are native sensor pixels: score the centre, which is what 10x shows.
        let box: CGRect
        if magnified {
            box = CGRect(x: w / 4, y: h / 4, width: w / 2, height: h / 2)
        } else {
            let c = FrameGeometry.center(options.focus)
            box = CGRect(x: c.x * CGFloat(w) - CGFloat(w) / 10, y: c.y * CGFloat(h) - CGFloat(h) / 10,
                         width: CGFloat(w) / 5, height: CGFloat(h) / 5)
        }
        let score = smooth(sharpness(in: box, w, h), options)

        if options.inverted {
            for i in 0..<(w * h) {
                pixels[i * 4] = 255 - pixels[i * 4]
                pixels[i * 4 + 1] = 255 - pixels[i * 4 + 1]
                pixels[i * 4 + 2] = 255 - pixels[i * 4 + 2]
            }
        }
        if options.peaking {
            // Magnified frames are softer per pixel than the 1x view, so lower the bar a little.
            let limit = options.sensitivity.threshold * (magnified ? 0.85 : 1)
            edges.withUnsafeBufferPointer { edges in
                for i in 0..<(w * h) where edges[i] > limit {
                    pixels[i * 4] = 255
                    pixels[i * 4 + 1] = 40
                    pixels[i * 4 + 2] = 40
                }
            }
        }
        guard var result = context.makeImage() else { return nil }
        if magnified && options.zoom == 10 {
            // Over USB the camera's own 10x equals its 5x, so 10x is the centre of the 5x view.
            result = result.cropping(to: CGRect(x: w / 4, y: h / 4, width: w / 2, height: h / 2)) ?? result
        }
        return LiveFrame(image: result, score: score)
    }

    /// Fills `edges` with |horizontal| + |vertical| brightness change after a 3x3 blur,
    /// which keeps JPEG noise from looking like detail. The border stays zero.
    private func measureEdges(_ pixels: UnsafePointer<UInt8>, _ w: Int, _ h: Int) {
        if gray.count != w * h {
            gray = [Float](repeating: 0, count: w * h)
            blurred = gray
            edges = gray
        }
        gray.withUnsafeMutableBufferPointer { g in
            blurred.withUnsafeMutableBufferPointer { b in
                edges.withUnsafeMutableBufferPointer { e in
                    for i in 0..<(w * h) {
                        g[i] = 0.299 * Float(pixels[i * 4]) + 0.587 * Float(pixels[i * 4 + 1])
                            + 0.114 * Float(pixels[i * 4 + 2])
                    }
                    for y in 0..<h {
                        let row = y * w, up = max(y - 1, 0) * w, down = min(y + 1, h - 1) * w
                        func column(_ x: Int) -> Float { g[up + x] + g[row + x] + g[down + x] }
                        b[row] = (2 * column(0) + column(1)) / 9
                        b[row + w - 1] = (column(w - 2) + 2 * column(w - 1)) / 9
                        for x in 1..<(w - 1) {
                            b[row + x] = (column(x - 1) + column(x) + column(x + 1)) / 9
                        }
                    }
                    for y in 1..<(h - 1) {
                        let row = y * w
                        for x in 1..<(w - 1) {
                            let i = row + x
                            e[i] = abs(b[i + 1] - b[i - 1]) + abs(b[i + w] - b[i - w])
                        }
                    }
                }
            }
        }
    }

    /// Mean squared edge strength (a "Tenengrad" focus measure). Higher is sharper.
    private func sharpness(in box: CGRect, _ w: Int, _ h: Int) -> Double {
        let x0 = max(Int(box.minX), 0) + 1, x1 = min(Int(box.maxX), w) - 1
        let y0 = max(Int(box.minY), 0) + 1, y1 = min(Int(box.maxY), h) - 1
        guard x1 > x0, y1 > y0 else { return 0 }
        var total = 0.0
        edges.withUnsafeBufferPointer { edges in
            for y in y0..<y1 {
                var sum: Float = 0
                for x in x0..<x1 { sum += edges[y * w + x] * edges[y * w + x] }
                total += Double(sum)
            }
        }
        return total / Double((x1 - x0) * (y1 - y0)) / 10
    }

    private func smooth(_ score: Double, _ options: Options) -> SharpnessScore? {
        if options.generation != seenGeneration {
            seenGeneration = options.generation
            average = nil
            best = 0
            spikes = 0
        }
        guard Date() >= options.settleUntil else { return nil }
        if let average, score > 3 * average + 5, spikes < 5 {
            spikes += 1  // a short spike is a corrupt frame, not real detail
            return SharpnessScore(current: average, best: best)
        }
        spikes = 0
        let smoothed = average.map { 0.6 * $0 + 0.4 * score } ?? score
        average = smoothed
        best = max(best, smoothed)
        return SharpnessScore(current: smoothed, best: best)
    }
}
