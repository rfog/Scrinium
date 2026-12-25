import AppKit
import Foundation

private let canvasSize: CGFloat = 1024

private func color(_ red: Int, _ green: Int, _ blue: Int, _ alpha: CGFloat = 1) -> NSColor {
    NSColor(calibratedRed: CGFloat(red) / 255, green: CGFloat(green) / 255,
             blue: CGFloat(blue) / 255, alpha: alpha)
}

private func roundedPath(_ rect: CGRect, radius: CGFloat) -> NSBezierPath {
    NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
}

private func drawBook(x: CGFloat, width: CGFloat, height: CGFloat, fill: NSColor) {
    let baseline: CGFloat = 310
    let rect = CGRect(x: x, y: baseline, width: width, height: height)
    let book = roundedPath(rect, radius: 24)
    fill.setFill()
    book.fill()
    NSColor(calibratedWhite: 1, alpha: 0.34).setStroke()
    book.lineWidth = 4
    book.stroke()

    let spine = NSBezierPath()
    spine.lineCapStyle = .round
    spine.lineWidth = 8
    NSColor(calibratedWhite: 1, alpha: 0.52).setStroke()
    spine.move(to: NSPoint(x: x + 23, y: baseline + 40))
    spine.line(to: NSPoint(x: x + 23, y: baseline + height - 42))
    spine.stroke()

    let bands = NSBezierPath()
    bands.lineCapStyle = .round
    bands.lineWidth = 6
    NSColor(calibratedWhite: 0.12, alpha: 0.12).setStroke()
    for offset in [CGFloat(36), CGFloat(54)] {
        bands.move(to: NSPoint(x: x + 45, y: baseline + offset))
        bands.line(to: NSPoint(x: x + width - 18, y: baseline + offset))
    }
    bands.stroke()
}

private func renderIcon(size: Int) throws -> Data {
    guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: size, pixelsHigh: size,
                                        bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                        isPlanar: false, colorSpaceName: .deviceRGB,
                                        bytesPerRow: 0, bitsPerPixel: 0),
          let context = NSGraphicsContext(bitmapImageRep: bitmap) else {
        throw NSError(domain: "AnaquelIcon", code: 1,
                      userInfo: [NSLocalizedDescriptionKey: "No se pudo crear el lienzo del icono."])
    }

    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = context
    context.imageInterpolation = .high
    context.shouldAntialias = true
    context.cgContext.scaleBy(x: CGFloat(size) / canvasSize, y: CGFloat(size) / canvasSize)
    context.cgContext.clear(CGRect(x: 0, y: 0, width: canvasSize, height: canvasSize))

    let background = roundedPath(CGRect(x: 56, y: 56, width: 912, height: 912), radius: 218)
    NSGradient(colors: [color(40, 154, 255), color(20, 103, 218), color(15, 69, 154)])!
        .draw(in: background, angle: -45)

    // A quiet upper-left highlight gives the solid system-blue icon some depth.
    NSGraphicsContext.saveGraphicsState()
    background.addClip()
    NSGradient(colors: [color(255, 255, 255, 0.20), color(255, 255, 255, 0)])!
        .draw(in: CGRect(x: 60, y: 520, width: 900, height: 450), angle: -90)
    NSGraphicsContext.restoreGraphicsState()

    let shelfShadow = NSShadow()
    shelfShadow.shadowColor = color(7, 30, 74, 0.34)
    shelfShadow.shadowBlurRadius = 20
    shelfShadow.shadowOffset = NSSize(width: 0, height: -10)
    shelfShadow.set()
    let shelf = roundedPath(CGRect(x: 190, y: 258, width: 644, height: 50), radius: 24)
    color(248, 251, 255).setFill()
    shelf.fill()
    NSShadow().set()

    drawBook(x: 242, width: 130, height: 344, fill: color(114, 226, 197))
    drawBook(x: 386, width: 143, height: 430, fill: color(248, 246, 235))
    drawBook(x: 543, width: 126, height: 376, fill: color(255, 145, 119))
    drawBook(x: 683, width: 102, height: 465, fill: color(255, 211, 106))

    NSGraphicsContext.restoreGraphicsState()
    guard let data = bitmap.representation(using: .png, properties: [:]) else {
        throw NSError(domain: "AnaquelIcon", code: 2,
                      userInfo: [NSLocalizedDescriptionKey: "No se pudo codificar el icono PNG."])
    }
    return data
}

let output = CommandLine.arguments.dropFirst().first.map(URL.init(fileURLWithPath:))
    ?? URL(fileURLWithPath: ".", isDirectory: true)
try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)

let variants: [(String, Int)] = [
    ("icon_16x16.png", 16), ("icon_16x16@2x.png", 32),
    ("icon_32x32.png", 32), ("icon_32x32@2x.png", 64),
    ("icon_128x128.png", 128), ("icon_128x128@2x.png", 256),
    ("icon_256x256.png", 256), ("icon_256x256@2x.png", 512),
    ("icon_512x512.png", 512), ("icon_512x512@2x.png", 1024),
]

for (name, size) in variants {
    try renderIcon(size: size).write(to: output.appendingPathComponent(name), options: .atomic)
}
