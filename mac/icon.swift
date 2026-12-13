// Draws the app icon (a lens with aperture blades). Usage: swift icon.swift <output.iconset>
import AppKit

func draw(_ size: CGFloat) -> NSBitmapImageRep {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(size), pixelsHigh: Int(size), bitsPerSample: 8,
                               samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                               bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let c = NSGraphicsContext.current!.cgContext
    c.scaleBy(x: size / 1024, y: size / 1024)
    func circle(_ r: CGFloat) -> NSBezierPath { NSBezierPath(ovalIn: NSRect(x: 512 - r, y: 512 - r, width: 2 * r, height: 2 * r)) }
    func grey(_ w: CGFloat) -> NSColor { NSColor(white: w, alpha: 1) }

    let tile = NSBezierPath(roundedRect: NSRect(x: 100, y: 100, width: 824, height: 824), xRadius: 185, yRadius: 185)
    NSGradient(starting: grey(0.30), ending: grey(0.10))!.draw(in: tile, angle: -90)
    NSGradient(starting: grey(0.05), ending: grey(0.38))!.draw(in: circle(330), angle: -90)
    NSGradient(starting: grey(0.16), ending: grey(0.06))!.draw(in: circle(306), angle: -90)

    c.saveGState()
    circle(262).addClip()
    NSGradient(colors: [NSColor(red: 0.45, green: 0.85, blue: 1, alpha: 1), NSColor(red: 0.12, green: 0.30, blue: 0.75, alpha: 1),
                        NSColor(red: 0.16, green: 0.08, blue: 0.36, alpha: 1)])!
        .draw(fromCenter: NSPoint(x: 470, y: 570), radius: 0, toCenter: NSPoint(x: 512, y: 512), radius: 270, options: [])
    // Seven blades, each covering everything outside one side of the opening.
    let blades = 7, opening: CGFloat = 118
    var edges: [NSBezierPath] = []
    for i in 0..<blades {
        let a = CGFloat(i) / CGFloat(blades) * 2 * .pi + 0.2, next = a + 2 * .pi / CGFloat(blades)
        func point(_ r: CGFloat, _ angle: CGFloat) -> NSPoint { NSPoint(x: 512 + r * cos(angle), y: 512 + r * sin(angle)) }
        let p = point(opening, a), q = point(opening, next)
        let dx = q.x - p.x, dy = q.y - p.y
        let blade = NSBezierPath()
        blade.move(to: p)
        blade.line(to: NSPoint(x: p.x + dx * 5, y: p.y + dy * 5))
        blade.line(to: point(900, next + 0.5))
        blade.line(to: point(900, a - 0.1))
        blade.close()
        grey(0.17 + 0.035 * CGFloat(i % 3)).setFill()
        blade.fill()
        let edge = NSBezierPath()
        edge.move(to: p)
        edge.line(to: NSPoint(x: p.x + dx * 5, y: p.y + dy * 5))
        edge.lineWidth = 5
        edges.append(edge)
    }
    grey(0.42).setStroke()
    edges.forEach { $0.stroke() }
    c.restoreGState()
    // Focus brackets.
    NSColor(red: 0.18, green: 0.85, blue: 0.45, alpha: 1).setStroke()
    for (sx, sy) in [(-1, -1), (-1, 1), (1, -1), (1, 1)] as [(CGFloat, CGFloat)] {
        let corner = NSBezierPath()
        corner.move(to: NSPoint(x: 512 + sx * 352, y: 512 + sy * 262))
        corner.line(to: NSPoint(x: 512 + sx * 352, y: 512 + sy * 352))
        corner.line(to: NSPoint(x: 512 + sx * 262, y: 512 + sy * 352))
        corner.lineWidth = 24
        corner.lineCapStyle = .round
        corner.lineJoinStyle = .round
        corner.stroke()
    }
    NSGraphicsContext.restoreGraphicsState()
    return rep
}

let folder = URL(fileURLWithPath: CommandLine.arguments[1])
try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
for points in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        let name = "icon_\(points)x\(points)\(scale == 2 ? "@2x" : "").png"
        try draw(CGFloat(points * scale)).representation(using: .png, properties: [:])!.write(to: folder.appendingPathComponent(name))
    }
}
