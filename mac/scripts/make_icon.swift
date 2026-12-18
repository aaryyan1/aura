// Draws Aura's app icon (a glowing ring) and writes an .iconset folder.
import AppKit

let out = CommandLine.arguments[1]
try? FileManager.default.createDirectory(atPath: out, withIntermediateDirectories: true)

func draw(_ px: Int) -> Data {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: px, pixelsHigh: px, bitsPerSample: 8, samplesPerPixel: 4,
                               hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let ctx = NSGraphicsContext.current!.cgContext
    let s = CGFloat(px)
    let inset = s * 0.1
    let rect = CGRect(x: inset, y: inset, width: s - 2 * inset, height: s - 2 * inset)
    let bg = CGPath(roundedRect: rect, cornerWidth: rect.width * 0.225, cornerHeight: rect.width * 0.225, transform: nil)
    ctx.addPath(bg); ctx.clip()
    let space = CGColorSpaceCreateDeviceRGB()
    let bgGrad = CGGradient(colorsSpace: space, colors: [NSColor(red: 0.07, green: 0.05, blue: 0.16, alpha: 1).cgColor,
                                                         NSColor(red: 0.01, green: 0.01, blue: 0.04, alpha: 1).cgColor] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(bgGrad, start: CGPoint(x: 0, y: s), end: CGPoint(x: 0, y: 0), options: [])
    let c = CGPoint(x: s / 2, y: s / 2)
    let r = rect.width * 0.28
    let colors: [NSColor] = [NSColor(red: 0.54, green: 0.36, blue: 1, alpha: 1), NSColor(red: 0.13, green: 0.83, blue: 0.99, alpha: 1),
                             NSColor(red: 1, green: 0.31, blue: 0.64, alpha: 1)]
    for pass in 0..<3 {
        let blur = [rect.width * 0.12, rect.width * 0.05, 0][pass]
        let width = [rect.width * 0.09, rect.width * 0.06, rect.width * 0.035][pass]
        let steps = 120
        for i in 0..<steps {
            let a0 = CGFloat(i) / CGFloat(steps) * 2 * .pi, a1 = CGFloat(i + 1) / CGFloat(steps) * 2 * .pi + 0.01
            let t = CGFloat(i) / CGFloat(steps) * 3
            let k = Int(t) % 3, f = t - floor(t)
            let col = colors[k].blended(withFraction: f, of: colors[(k + 1) % 3])!
            let color = pass == 2 ? col.blended(withFraction: 0.35, of: .white)! : col
            ctx.setShadow(offset: .zero, blur: blur, color: col.cgColor)
            ctx.setStrokeColor(color.cgColor)
            ctx.setLineWidth(width)
            ctx.setLineCap(.round)
            ctx.addArc(center: c, radius: r, startAngle: a0, endAngle: a1, clockwise: false)
            ctx.strokePath()
        }
    }
    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

for size in [16, 32, 128, 256, 512] {
    try! draw(size).write(to: URL(fileURLWithPath: "\(out)/icon_\(size)x\(size).png"))
    try! draw(size * 2).write(to: URL(fileURLWithPath: "\(out)/icon_\(size)x\(size)@2x.png"))
}
