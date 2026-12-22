import AppKit
import SwiftUI
import simd

struct Palette: Equatable {
    var primary: SIMD4<Float>
    var secondary: SIMD4<Float>
    var accent: SIMD4<Float>

    static let `default` = Palette(primary: SIMD4(0.54, 0.36, 1.0, 1), secondary: SIMD4(0.13, 0.83, 0.99, 1), accent: SIMD4(1.0, 0.31, 0.64, 1))

    var colors: [Color] { [primary, secondary, accent].map { Color(red: Double($0.x), green: Double($0.y), blue: Double($0.z)) } }
    var primaryColor: Color { colors[0] }
    var secondaryColor: Color { colors[1] }
    var accentColor: Color { colors[2] }
}

/// Picks three vivid colors from album art with a small k-means over a downscaled image.
enum PaletteExtractor {
    static func extract(from image: NSImage) -> Palette {
        guard let cg = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return .default }
        let side = 32
        var pixels = [UInt8](repeating: 0, count: side * side * 4)
        guard let ctx = CGContext(data: &pixels, width: side, height: side, bitsPerComponent: 8, bytesPerRow: side * 4,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return .default }
        ctx.interpolationQuality = .medium
        ctx.draw(cg, in: CGRect(x: 0, y: 0, width: side, height: side))

        var points: [SIMD3<Float>] = []
        points.reserveCapacity(side * side)
        for i in stride(from: 0, to: pixels.count, by: 4) {
            points.append(SIMD3(Float(pixels[i]), Float(pixels[i + 1]), Float(pixels[i + 2])) / 255)
        }

        let k = 6
        var centers: [SIMD3<Float>] = (0..<k).map { points[($0 * points.count) / k + points.count / (2 * k)] }
        var assign = [Int](repeating: 0, count: points.count)
        for _ in 0..<10 {
            for (i, p) in points.enumerated() {
                var best = 0; var bd = Float.greatestFiniteMagnitude
                for (c, center) in centers.enumerated() {
                    let d = simd_length_squared(p - center)
                    if d < bd { bd = d; best = c }
                }
                assign[i] = best
            }
            var sums = [SIMD3<Float>](repeating: .zero, count: k)
            var counts = [Float](repeating: 0, count: k)
            for (i, a) in assign.enumerated() { sums[a] += points[i]; counts[a] += 1 }
            for c in 0..<k where counts[c] > 0 { centers[c] = sums[c] / counts[c] }
        }
        var counts = [Float](repeating: 0, count: k)
        for a in assign { counts[a] += 1 }

        struct Cand { var rgb: SIMD3<Float>; var h: Float; var s: Float; var b: Float; var share: Float; var score: Float }
        var cands: [Cand] = []
        for c in 0..<k where counts[c] > 0 {
            let (h, s, b) = hsb(centers[c])
            let share = counts[c] / Float(points.count)
            // Mostly "how much of the cover is this colour", with a mild preference for colour over grey/black.
            // (A strong preference for saturation let a tiny orange speck beat a cover that is all sand.)
            let score = share * (0.55 + s * 0.6) * (0.25 + b)
            cands.append(Cand(rgb: centers[c], h: h, s: s, b: b, share: share, score: score))
        }
        cands.sort { $0.score > $1.score }
        guard let first = cands.first else { return .default }

        func hueDist(_ a: Float, _ b: Float) -> Float { let d = abs(a - b); return min(d, 1 - d) }
        var picked = [first]
        for c in cands.dropFirst() where picked.count < 3 && c.share > 0.09 {
            if picked.allSatisfy({ hueDist($0.h, c.h) > 0.06 || abs($0.b - c.b) > 0.3 || abs($0.s - c.s) > 0.25 }) { picked.append(c) }
        }
        while picked.count < 3 {
            // Nearly one colour: use lighter and deeper shades of it rather than inventing new hues.
            var c = first
            if picked.count == 1 { c.b = min(1, c.b * 1.25 + 0.1); c.s *= 0.8 } else { c.h = (first.h + 0.03).truncatingRemainder(dividingBy: 1); c.s = min(1, c.s * 1.15) }
            picked.append(c)
        }

        // Faithful, but bright enough to glow: keep each colour's hue and roughly its saturation, only lifting
        // dark colours. Muted covers stay muted (sand → sand, not orange); vivid covers stay vivid.
        let vivid = picked.map { c -> SIMD4<Float> in
            let s = c.s < 0.08 ? c.s : min(1, c.s * 1.12 + 0.02)
            let b = max(c.b, 0.72)
            let rgb = rgbFrom(h: c.h, s: s, b: b)
            return SIMD4(rgb.x, rgb.y, rgb.z, 1)
        }
        return Palette(primary: vivid[0], secondary: vivid[1], accent: vivid[2])
    }

    private static func hsb(_ c: SIMD3<Float>) -> (Float, Float, Float) {
        let mx = max(c.x, c.y, c.z), mn = min(c.x, c.y, c.z), d = mx - mn
        var h: Float = 0
        if d > 0 {
            if mx == c.x { h = ((c.y - c.z) / d).truncatingRemainder(dividingBy: 6) }
            else if mx == c.y { h = (c.z - c.x) / d + 2 }
            else { h = (c.x - c.y) / d + 4 }
            h /= 6
            if h < 0 { h += 1 }
        }
        return (h, mx == 0 ? 0 : d / mx, mx)
    }

    private static func rgbFrom(h: Float, s: Float, b: Float) -> SIMD3<Float> {
        let c = NSColor(hue: CGFloat(h), saturation: CGFloat(s), brightness: CGFloat(b), alpha: 1).usingColorSpace(.sRGB)!
        return SIMD3(Float(c.redComponent), Float(c.greenComponent), Float(c.blueComponent))
    }
}
