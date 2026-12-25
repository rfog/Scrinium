// Thumbnails for the icon view: the first page of a PDF, or a picture (an ePub cover the app has taken out of the book) brought down to size,
// written as JPEG on white. One process serves every request: it reads one line per request from standard input,
// «pdf|image <TAB> input <TAB> output.jpg <TAB> longer side [<TAB> page, from 1]», and answers one line: «ok», «none» (nothing to draw) or «err <reason>».
// CoreGraphics only (no AppKit), so it runs without a window server session of its own.
import Foundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers

func writeJPEG(_ image: CGImage, to path: String) -> Bool {
    guard let destination = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, UTType.jpeg.identifier as CFString, 1, nil) else { return false }
    CGImageDestinationAddImage(destination, image, [kCGImageDestinationLossyCompressionQuality: 0.8] as CFDictionary)
    return CGImageDestinationFinalize(destination)
}

/// A white RGB canvas of that size with something drawn on it: JPEG has no transparency, and a transparent page or cover would come out black.
func onWhite(width: Int, height: Int, draw: (CGContext) -> Void) -> CGImage? {
    guard width > 0, height > 0,
          let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
    context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    context.interpolationQuality = .high
    draw(context)
    return context.makeImage()
}

func renderPDF(_ input: String, _ maxSide: Int, _ number: Int) -> CGImage? {
    guard let document = CGPDFDocument(URL(fileURLWithPath: input) as CFURL) else { return nil }
    // A PDF with an owner password only still opens; one that needs a password to be read gives no picture
    if document.isEncrypted && !document.isUnlocked && !document.unlockWithPassword("") { return nil }
    guard document.numberOfPages >= number, let page = document.page(at: number) else { return nil }
    let box = page.getBoxRect(.cropBox)
    var width = box.width, height = box.height
    let rotation = ((page.rotationAngle % 360) + 360) % 360
    if rotation == 90 || rotation == 270 { swap(&width, &height) }
    guard width > 0, height > 0 else { return nil }
    let scale = CGFloat(maxSide) / max(width, height)
    let pixelWidth = max(1, Int((width * scale).rounded())), pixelHeight = max(1, Int((height * scale).rounded()))
    return onWhite(width: pixelWidth, height: pixelHeight) { context in
        // getDrawingTransform never enlarges, so scale by hand and let it turn the page and fit it
        context.scaleBy(x: scale, y: scale)
        context.concatenate(page.getDrawingTransform(.cropBox, rect: CGRect(x: 0, y: 0, width: width, height: height), rotate: 0, preserveAspectRatio: true))
        context.drawPDFPage(page)
    }
}

func shrinkImage(_ input: String, _ maxSide: Int) -> CGImage? {
    guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: input) as CFURL, nil) else { return nil }
    let options = [kCGImageSourceCreateThumbnailFromImageAlways: true,
                   kCGImageSourceThumbnailMaxPixelSize: maxSide,
                   kCGImageSourceCreateThumbnailWithTransform: true] as CFDictionary
    guard let picture = CGImageSourceCreateThumbnailAtIndex(source, 0, options) else { return nil }
    return onWhite(width: picture.width, height: picture.height) { context in
        context.draw(picture, in: CGRect(x: 0, y: 0, width: picture.width, height: picture.height))
    }
}

setvbuf(stdout, nil, _IOLBF, 0)
while let line = readLine() {
    let parts = line.components(separatedBy: "\t")
    guard parts.count == 4 || parts.count == 5, let size = Int(parts[3]), size >= 16, size <= 2048, parts[0] == "pdf" || parts[0] == "image",
          let number = parts.count == 5 ? Int(parts[4]) : 1, number >= 1 else {
        print("err petición no válida")
        continue
    }
    let answer: String = autoreleasepool {
        guard let image = parts[0] == "pdf" ? renderPDF(parts[1], size, number) : shrinkImage(parts[1], size) else { return "none" }
        return writeJPEG(image, to: parts[2]) ? "ok" : "err no se pudo escribir la miniatura"
    }
    print(answer)
}
