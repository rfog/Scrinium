import AppKit
import Foundation
import PDFKit
import Vision
import CoreGraphics
import ImageIO

struct OCRLine: Encodable {
    let text: String
    let x: Double
    let y: Double
    let width: Double
    let height: Double
}
struct OCRPage: Encodable {
    let pixelWidth: Int
    let pixelHeight: Int
    let text: String
    let rotation: Int
    let sourceIndex: Int
    let isReadable: Bool
    let lines: [OCRLine]
}
struct OCRDocument: Encodable { let pages: [OCRPage]; let unreadablePages: Int }

func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(2)
}

func resized(_ image: CGImage, maximumDimension: Int) -> CGImage {
    let longest = max(image.width, image.height)
    guard longest > maximumDimension else { return image }
    let scale = Double(maximumDimension) / Double(longest)
    let width = max(1, Int((Double(image.width) * scale).rounded()))
    let height = max(1, Int((Double(image.height) * scale).rounded()))
    guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
        return image
    }
    context.interpolationQuality = .high
    context.setFillColor(NSColor.white.cgColor)
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
    return context.makeImage() ?? image
}

func rotated(_ image: CGImage, quarterTurns: Int) -> CGImage {
    let turns = ((quarterTurns % 4) + 4) % 4
    guard turns != 0 else { return image }
    let angle = CGFloat(turns) * .pi / 2
    let transform = CGAffineTransform(rotationAngle: angle)
    let sourceRect = CGRect(x: 0, y: 0, width: image.width, height: image.height)
    let bounds = sourceRect.applying(transform).standardized
    let width = max(1, Int(ceil(bounds.width)))
    let height = max(1, Int(ceil(bounds.height)))
    guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
        return image
    }
    context.interpolationQuality = .high
    context.setFillColor(NSColor.white.cgColor)
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    context.translateBy(x: -bounds.minX, y: -bounds.minY)
    context.concatenate(transform)
    context.draw(image, in: sourceRect)
    return context.makeImage() ?? image
}

func orientationStopWords(_ languages: [String]) -> Set<String> {
    var words = Set<String>()
    for language in languages {
        switch language.lowercased().prefix(2) {
        case "es": words.formUnion("el la los las de del que y en un una es se no por con para su al lo como más pero sus le ya o este si porque esta entre cuando muy sin sobre también me hasta hay donde quien desde todo nos".split(separator: " ").map(String.init))
        case "en": words.formUnion("the of and to in is that for it with as was on are by this be from at or an have not you but they his her which their".split(separator: " ").map(String.init))
        case "fr": words.formUnion("le la les des du de un une et en est que qui dans pour pas sur au avec ce il elle ne se sont plus par mais ou nous vous leur cette ces aux été".split(separator: " ").map(String.init))
        case "de": words.formUnion("der die das und ist nicht ein eine zu den dem mit von für auf sich auch es im des dass werden wird sie er wie aber oder wir bei noch nach aus".split(separator: " ").map(String.init))
        case "it": words.formUnion("il lo la le gli di del della che e è un una per con non sono in da come più ma anche si al dei delle nel questo suo loro essere".split(separator: " ").map(String.init))
        case "pt": words.formUnion("o a os as de do da dos das que e em um uma é não se para com por mais como mas foi ao ele ela seu sua são também já muito nos".split(separator: " ").map(String.init))
        case "nl": words.formUnion("de het een en van in is dat op te zijn met voor niet aan er ook als bij maar om uit door ze hij wordt naar nog dan".split(separator: " ").map(String.init))
        case "ca": words.formUnion("el la els les de del que i en un una és es no per amb per al com més però seu seva són també ja molt aquest aquesta".split(separator: " ").map(String.init))
        default: break
        }
    }
    return words
}

func recognitionMetrics(_ observations: [VNRecognizedTextObservation], stopWords: Set<String>) -> (common: Int, readable: Int, horizontalLines: Int, descendingLines: Int, ascendingLines: Int) {
    let text = observations.compactMap { $0.topCandidates(1).first?.string }.joined(separator: " ").lowercased()
    let words = text.split { !$0.isLetter }
    var common = 0
    var readable = 0
    let horizontalLines = observations.filter { $0.boundingBox.width >= $0.boundingBox.height * 1.5 }.count
    var descendingLines = 0
    var ascendingLines = 0
    if observations.count > 1 {
        for index in 1..<observations.count {
            let previous = observations[index - 1].boundingBox.midY
            let current = observations[index].boundingBox.midY
            if current < previous { descendingLines += 1 }
            else if current > previous { ascendingLines += 1 }
        }
    }
    let vowels = Set("aeiouáéíóúàèìòùâêîôûäëïöü")
    for word in words {
        if stopWords.contains(String(word)) { common += 1 }
        let letters = word.filter(\.isLetter)
        guard word.count >= 3, letters.count >= 3, Double(letters.count) >= Double(word.count) * 0.9 else { continue }
        let vowelCount = letters.filter { vowels.contains($0) }.count
        let share = Double(vowelCount) / Double(letters.count)
        if share >= 0.25 && share <= 0.7 { readable += 1 }
    }
    return (common, readable, horizontalLines, descendingLines, ascendingLines)
}

/// Two processes reading at once (Scrinium and the OCR application) only slow each other down. Each takes its turn; the system gives it back if the process ends.
let readingTurn = open(NSTemporaryDirectory() + "com.rfog.Scrinium.vision.lock", O_CREAT | O_RDWR | O_CLOEXEC, 0o600)

func recognize(_ image: CGImage, languages: [String]) throws -> [VNRecognizedTextObservation] {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = true
    request.recognitionLanguages = languages
    if readingTurn >= 0 { flock(readingTurn, LOCK_EX) }
    defer { if readingTurn >= 0 { flock(readingTurn, LOCK_UN) } }
    try VNImageRequestHandler(cgImage: image).perform([request])
    return request.results ?? []
}

func detectQuarterTurn(_ source: CGImage, languages: [String]) throws -> Int {
    let sample = resized(source, maximumDimension: 1800)
    let stopWords = orientationStopWords(languages)
    var bestTurn = 0
    var bestMetrics = recognitionMetrics(try recognizePatiently(sample, languages: languages), stopWords: stopWords)
    let alreadyUpright = bestMetrics.horizontalLines >= 3 && bestMetrics.descendingLines >= bestMetrics.ascendingLines * 2 + 2
    // Vision can occasionally report horizontal lines and normal reading order for sideways
    // text on a landscape scan. Keep the fast path for portrait pages, but compare the
    // alternative turns before treating a landscape image as upright.
    if (alreadyUpright && sample.height >= sample.width) || (bestMetrics.common == 0 && bestMetrics.readable == 0) { return 0 }
    for turn in [1, 3, 2] {
        let candidate = rotated(sample, quarterTurns: turn)
        let metrics = recognitionMetrics(try recognizePatiently(candidate, languages: languages), stopWords: stopWords)
        let byCommonWords = metrics.common >= 6 && metrics.common > bestMetrics.common * 2 + 4
        let byWordShape = metrics.readable >= 3 && metrics.readable >= bestMetrics.readable * 2 + 2 && metrics.common >= bestMetrics.common
        let byLineOrientation = metrics.horizontalLines >= 3 && metrics.horizontalLines >= bestMetrics.horizontalLines * 2 + 2 &&
            metrics.readable >= max(3, bestMetrics.readable / 2) && metrics.common >= bestMetrics.common
        let byReadingOrder = metrics.horizontalLines >= 3 && metrics.descendingLines >= bestMetrics.descendingLines + max(2, bestMetrics.ascendingLines / 2) &&
            metrics.readable >= max(3, bestMetrics.readable / 2) && metrics.common >= bestMetrics.common
        if byCommonWords || byWordShape || byLineOrientation || byReadingOrder {
            bestTurn = turn
            bestMetrics = metrics
        }
    }
    return bestTurn
}

let passwordStdinFlag = "--password-stdin"
let arguments = CommandLine.arguments.filter { $0 != passwordStdinFlag }

/// Counter-clockwise quarter turns that make a page upright, from the direction Vision reports for its lines (it reads text
/// in any orientation, so counting words cannot tell). Nil when too few lines agree to be sure.
func quarterTurnsFromLineDirection(_ observations: [VNRecognizedTextObservation], width: Int, height: Int) -> Int? {
    var votes = [0, 0, 0, 0]
    for observation in observations {
        let dx = (observation.bottomRight.x - observation.bottomLeft.x) * CGFloat(width)
        let dy = (observation.bottomRight.y - observation.bottomLeft.y) * CGFloat(height)
        guard abs(dx) + abs(dy) > 1 else { continue }
        let degrees = atan2(dy, dx) * 180 / .pi
        let direction = ((Int((degrees / 90).rounded()) % 4) + 4) % 4 // 0 right, 1 up, 2 left, 3 down
        votes[direction] += 1
    }
    let total = votes.reduce(0, +)
    guard total >= 3, let best = votes.indices.max(by: { votes[$0] < votes[$1] }), Double(votes[best]) >= Double(total) * 0.6 else { return nil }
    return (4 - best) % 4
}

func readPasswordIfRequested() -> String? {
    guard CommandLine.arguments.contains(passwordStdinFlag) else { return nil }
    let data = FileHandle.standardInput.readDataToEndOfFile()
    guard let password = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .newlines), !password.isEmpty else {
        fail("No se recibió la contraseña del PDF.")
    }
    return password
}

func openPdf(_ url: URL, password: String?) -> PDFDocument {
    guard let document = PDFDocument(url: url) else { fail("No se pudo abrir el PDF: \(url.lastPathComponent)") }
    if document.isLocked {
        guard let password else { fail("El PDF está protegido con contraseña.") }
        guard document.unlock(withPassword: password) else { fail("La contraseña del PDF no es correcta.") }
    }
    return document
}

func annotationColor(_ name: String) -> NSColor {
    if name.count == 7, name.first == "#", let hex = UInt32(name.dropFirst(), radix: 16) {
        return NSColor(deviceRed: CGFloat((hex >> 16) & 0xFF) / 255,
                       green: CGFloat((hex >> 8) & 0xFF) / 255,
                       blue: CGFloat(hex & 0xFF) / 255,
                       alpha: 1)
    }
    switch name.lowercased() {
    case "green": return NSColor.systemGreen
    case "blue": return NSColor.systemBlue
    case "pink": return NSColor.systemPink
    case "red": return NSColor.systemRed
    case "black": return NSColor.black
    case "yellow": return NSColor.systemYellow
    default: return NSColor.labelColor
    }
}

func scanImage(_ path: String, thickness: Int, background: Int, removeSpecks: Bool, quarterTurns: Int) -> NSImage? {
    let maxDimension = [1500.0, 2400.0, 3600.0][min(2, max(0, background))]
    guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil),
          let cgImage = CGImageSourceCreateThumbnailAtIndex(source, 0, [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceThumbnailMaxPixelSize: Int(maxDimension),
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true,
          ] as CFDictionary) else { fail("ImageIO no pudo decodificar: \(URL(fileURLWithPath: path).lastPathComponent)") }
    let orientedImage = rotated(cgImage, quarterTurns: quarterTurns)
    let scale = min(1.0, maxDimension / Double(max(orientedImage.width, orientedImage.height)))
    let width = max(1, Int(Double(orientedImage.width) * scale))
    let height = max(1, Int(Double(orientedImage.height) * scale))
    guard let bitmap = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                 space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else {
        fail("No se pudo reservar el bitmap de salida.")
    }
    bitmap.interpolationQuality = .high
    bitmap.setFillColor(NSColor.white.cgColor)
    bitmap.fill(CGRect(x: 0, y: 0, width: width, height: height))
    bitmap.draw(orientedImage, in: CGRect(x: 0, y: 0, width: width, height: height))
    guard let pixelData = bitmap.data else { fail("No se pudo leer el bitmap procesado.") }
    let pixels = pixelData.bindMemory(to: UInt8.self, capacity: width * height * 4)
    let contrast = [0.92, 1.0, 1.12][min(2, max(0, thickness))]
    for index in stride(from: 0, to: width * height * 4, by: 4) {
        for channel in 0..<3 {
            let value = Double(pixels[index + channel])
            pixels[index + channel] = UInt8(min(255, max(0, Int(128 + (value - 128) * contrast))))
        }
    }
    if removeSpecks && width > 2 && height > 2 {
        let original = Array(UnsafeBufferPointer(start: pixels, count: width * height * 4))
        for y in 1..<(height - 1) {
            for x in 1..<(width - 1) {
                let offset = (y * width + x) * 4
                let luminance = (Int(original[offset]) + Int(original[offset + 1]) + Int(original[offset + 2])) / 3
                if luminance >= 80 { continue }
                var isolated = true
                for dy in -1...1 where isolated {
                    for dx in -1...1 where dx != 0 || dy != 0 {
                        let neighbor = ((y + dy) * width + x + dx) * 4
                        let neighborLuma = (Int(original[neighbor]) + Int(original[neighbor + 1]) + Int(original[neighbor + 2])) / 3
                        if neighborLuma < 205 { isolated = false; break }
                    }
                }
                if isolated { pixels[offset] = 255; pixels[offset + 1] = 255; pixels[offset + 2] = 255 }
            }
        }
    }
    guard let rendered = bitmap.makeImage() else { fail("No se pudo crear la imagen procesada: \(URL(fileURLWithPath: path).lastPathComponent)") }
    let pageWidth = rendered.width >= rendered.height ? 842.0 : 595.0
    let pageHeight = rendered.width >= rendered.height ? 595.0 : 842.0
    let pointScale = min(pageWidth / Double(rendered.width), pageHeight / Double(rendered.height))
    return NSImage(cgImage: rendered, size: NSSize(width: Double(rendered.width) * pointScale, height: Double(rendered.height) * pointScale))
}

if arguments.count >= 4 && arguments[1] == "--images-to-pdf" {
    let output = URL(fileURLWithPath: arguments[2])
    func intOption(_ name: String, _ fallback: Int) -> Int {
        arguments.first(where: { $0.hasPrefix(name + "=") }).flatMap { Int($0.dropFirst(name.count + 1)) } ?? fallback
    }
    let thickness = min(2, max(0, intOption("--scan-thickness", 1)))
    let background = min(2, max(0, intOption("--scan-background", 1)))
    let removeSpecks = intOption("--scan-remove-specks", 1) != 0
    let rotations = arguments.first(where: { $0.hasPrefix("--rotations=") })?.dropFirst("--rotations=".count).split(separator: ",").compactMap { Int($0) }.map { min(3, max(0, $0)) } ?? []
    let images = arguments.dropFirst(3).filter { !$0.hasPrefix("--scan-") && !$0.hasPrefix("--languages=") && !$0.hasPrefix("--rotations=") }
    let document = PDFDocument()
    for (index, path) in images.enumerated() {
        let rotation = index < rotations.count ? rotations[index] : 0
        guard let image = scanImage(path, thickness: thickness, background: background, removeSpecks: removeSpecks, quarterTurns: rotation),
              let page = PDFPage(image: image) else { fail("No se pudo convertir la imagen: \(URL(fileURLWithPath: path).lastPathComponent)") }
        document.insert(page, at: document.pageCount)
    }
    guard document.pageCount > 0, document.write(to: output) else { fail("No se pudo escribir el PDF de imágenes.") }
    exit(0)
}

if arguments.count >= 6 && arguments.count <= 7 && arguments[1] == "--highlight-pdf" {
    let input = URL(fileURLWithPath: arguments[2])
    let query = arguments[3].trimmingCharacters(in: .whitespacesAndNewlines)
    let output = URL(fileURLWithPath: arguments[4])
    let colorName = arguments.first(where: { $0.hasPrefix("--highlight-color=") })?.components(separatedBy: "=").last ?? "yellow"
    // highlight, underline or strikeOut: real markup annotations that any viewer (and Anaquel for Windows) reads with the text they cover
    let kindName = arguments.first(where: { $0.hasPrefix("--markup-kind=") })?.components(separatedBy: "=").last ?? "highlight"
    let subtype: PDFAnnotationSubtype = kindName == "underline" ? .underline : kindName == "strikeOut" ? .strikeOut : .highlight
    guard !query.isEmpty, let document = PDFDocument(url: input), document.pageCount > 0 else { fail("No se pudo abrir el PDF o la búsqueda está vacía.") }
    let selections = document.findString(query, withOptions: .caseInsensitive)
    var count = 0
    for selection in selections {
        // One annotation per line, with its quadrilateral (relative to the annotation's bounds): a match that wraps does not mark the lines between
        for line in selection.selectionsByLine() {
            for page in line.pages {
                let bounds = line.bounds(for: page)
                guard bounds.width > 0, bounds.height > 0 else { continue }
                let annotation = PDFAnnotation(bounds: bounds, forType: subtype, withProperties: nil)
                annotation.quadrilateralPoints = [
                    NSValue(point: NSPoint(x: 0, y: bounds.height)), NSValue(point: NSPoint(x: bounds.width, y: bounds.height)),
                    NSValue(point: NSPoint(x: 0, y: 0)), NSValue(point: NSPoint(x: bounds.width, y: 0)),
                ]
                annotation.color = annotationColor(colorName)
                page.addAnnotation(annotation)
                count += 1
            }
        }
    }
    guard count > 0 else { fail("PDFKit no encontró texto para resaltar.") }
    guard document.write(to: output) else { fail("No se pudo guardar el PDF anotado.") }
    print(count)
    exit(0)
}

if arguments.count == 8 && arguments[1] == "--note-pdf" {
    let input = URL(fileURLWithPath: arguments[2])
    guard let pageNumber = Int(arguments[3]), pageNumber > 0 else { fail("El número de página no es válido.") }
    let note = arguments[4].trimmingCharacters(in: .whitespacesAndNewlines)
    let output = URL(fileURLWithPath: arguments[5])
    let noteColorName = arguments.first(where: { $0.hasPrefix("--note-color=") })?.components(separatedBy: "=").last ?? "system"
    let noteSize = arguments.first(where: { $0.hasPrefix("--note-size=") })?.components(separatedBy: "=").last.flatMap(Int.init) ?? 13
    guard !note.isEmpty, let document = PDFDocument(url: input), pageNumber <= document.pageCount,
          let page = document.page(at: pageNumber - 1) else { fail("No se pudo abrir el PDF, la página o la nota.") }
    let pageBounds = page.bounds(for: .mediaBox)
    let bounds = CGRect(x: pageBounds.minX + 42, y: pageBounds.maxY - 150,
                        width: max(120, min(pageBounds.width - 84, 320)), height: 92)
    let annotation = PDFAnnotation(bounds: bounds, forType: .freeText, withProperties: nil)
    annotation.contents = note
    page.addAnnotation(annotation)
    annotation.font = NSFont.systemFont(ofSize: CGFloat(min(36, max(8, noteSize))))
    annotation.fontColor = annotationColor(noteColorName)
    annotation.color = NSColor.systemYellow.withAlphaComponent(0.30)
    let resolvedNoteColor = annotationColor(noteColorName).usingColorSpace(.deviceRGB) ?? NSColor.labelColor
    let defaultAppearance = String(format: "%.4f %.4f %.4f rg /Helv %d Tf",
                                   resolvedNoteColor.redComponent, resolvedNoteColor.greenComponent,
                                   resolvedNoteColor.blueComponent, min(36, max(8, noteSize)))
    _ = annotation.setValue(defaultAppearance, forAnnotationKey: PDFAnnotationKey(rawValue: "DA"))
    guard document.write(to: output) else { fail("No se pudo guardar la nota PDF.") }
    print(1)
    exit(0)
}

if arguments.count == 8 && arguments[1] == "--ink-pdf" {
    let input = URL(fileURLWithPath: arguments[2])
    guard let pageNumber = Int(arguments[3]), pageNumber > 0 else { fail("El número de página no es válido.") }
    let output = URL(fileURLWithPath: arguments[4])
    let colorName = arguments[5]
    let lineWidth = min(24.0, max(1.0, Double(arguments[6]) ?? 3.0))
    guard let data = arguments[7].data(using: .utf8),
          let strokes = try? JSONSerialization.jsonObject(with: data) as? [[[Double]]],
          !strokes.isEmpty, strokes.count <= 200,
          let document = PDFDocument(url: input), pageNumber <= document.pageCount,
          let page = document.page(at: pageNumber - 1) else { fail("No se pudieron leer los trazos o el PDF.") }
    var annotationCount = 0
    for stroke in strokes {
        guard stroke.count >= 2, stroke.count <= 10000,
              stroke.allSatisfy({ $0.count == 2 && $0.allSatisfy({ $0.isFinite && $0 >= 0 && $0 <= 1 }) }) else { fail("El trazo contiene coordenadas no válidas.") }
        let bounds = page.bounds(for: .mediaBox)
        let annotation = PDFAnnotation(bounds: bounds, forType: .ink, withProperties: nil)
        annotation.color = annotationColor(colorName)
        let border = PDFBorder()
        border.lineWidth = CGFloat(lineWidth)
        annotation.border = border
        let path = NSBezierPath()
        path.lineWidth = CGFloat(lineWidth)
        for (index, point) in stroke.enumerated() {
            let position = NSPoint(x: bounds.minX + point[0] * bounds.width,
                                   y: bounds.maxY - point[1] * bounds.height)
            if index == 0 { path.move(to: position) } else { path.line(to: position) }
        }
        annotation.add(path)
        page.addAnnotation(annotation)
        annotationCount += 1
    }
    guard document.write(to: output) else { fail("No se pudo guardar el PDF con trazos.") }
    print(annotationCount)
    exit(0)
}

if arguments.count == 3 && arguments[1] == "--inspect-pdf-annotations" {
    guard let document = PDFDocument(url: URL(fileURLWithPath: arguments[2])) else { fail("No se pudo abrir el PDF para inspeccionar anotaciones.") }
    let annotations = (0..<document.pageCount).compactMap { index in document.page(at: index).map { (index + 1, $0) } }
        .flatMap { pageNumber, page in page.annotations.map { (pageNumber, $0) } }
    let values: [[String: Any]] = annotations.map { pageNumber, annotation in
        let color = annotation.color.usingColorSpace(.deviceRGB) ?? NSColor.clear
        let fontColor = annotation.fontColor?.usingColorSpace(.deviceRGB) ?? NSColor.clear
        return ["page": pageNumber, "type": annotation.type ?? "", "contents": annotation.contents ?? "",
                "red": Double(color.redComponent), "green": Double(color.greenComponent),
                "blue": Double(color.blueComponent), "alpha": Double(color.alphaComponent),
                "textRed": Double(fontColor.redComponent), "textGreen": Double(fontColor.greenComponent),
                "textBlue": Double(fontColor.blueComponent),
                "fontSize": Double(annotation.font?.pointSize ?? 0),
                "pathCount": annotation.paths?.count ?? 0,
                "lineWidth": Double(annotation.border?.lineWidth ?? 0),
                "da": annotation.value(forAnnotationKey: PDFAnnotationKey(rawValue: "DA")) as? String ?? "",
                "keys": annotation.annotationKeyValues.map { "\($0.key)=\($0.value)" }.joined(separator: ";")]
    }
    guard let data = try? JSONSerialization.data(withJSONObject: values, options: [.sortedKeys]),
          let json = String(data: data, encoding: .utf8) else { fail("No se pudieron serializar las anotaciones.") }
    print(json)
    exit(0)
}

if arguments.count >= 6 && arguments[1] == "--render-pdf" {
    let input = URL(fileURLWithPath: arguments[2])
    let password = readPasswordIfRequested()
    let document = openPdf(input, password: password)
    guard let pageNumber = Int(arguments[3]), pageNumber > 0,
          let maxDimension = Int(arguments[5]), maxDimension >= 256, maxDimension <= 4096,
          pageNumber <= document.pageCount,
          let page = document.page(at: pageNumber - 1) else { fail("No se pudo abrir esa página del PDF.") }
    let bounds = page.bounds(for: .mediaBox)
    guard bounds.width > 0, bounds.height > 0 else { fail("La página del PDF no tiene dimensiones válidas.") }
    let scale = CGFloat(maxDimension) / max(bounds.width, bounds.height)
    let target = CGSize(width: max(1, bounds.width * scale), height: max(1, bounds.height * scale))
    if let query = arguments.first(where: { $0.hasPrefix("--highlight-query=") })?
        .dropFirst("--highlight-query=".count).trimmingCharacters(in: .whitespacesAndNewlines), !query.isEmpty {
        for selection in document.findString(query, withOptions: .caseInsensitive) where selection.pages.contains(where: { $0 === page }) {
            let selectionBounds = selection.bounds(for: page)
            guard selectionBounds.width > 0, selectionBounds.height > 0 else { continue }
            let highlight = PDFAnnotation(bounds: selectionBounds, forType: .highlight, withProperties: nil)
            highlight.color = NSColor.systemYellow.withAlphaComponent(0.45)
            page.addAnnotation(highlight)
        }
    }
    let image = page.thumbnail(of: target, for: .mediaBox)
    var rect = CGRect(origin: .zero, size: image.size)
    guard let cgImage = image.cgImage(forProposedRect: &rect, context: nil, hints: nil) else { fail("No se pudo representar la página.") }
    let bitmap = NSBitmapImageRep(cgImage: cgImage)
    guard let data = bitmap.representation(using: .png, properties: [:]) else { fail("No se pudo codificar la vista previa PNG.") }
    do { try data.write(to: URL(fileURLWithPath: arguments[4]), options: .atomic) }
    catch { fail("No se pudo guardar la vista previa: \(error.localizedDescription)") }
    exit(0)
}

if arguments.count >= 5 && arguments[1] == "--render-pdf-thumbnails" {
    let input = URL(fileURLWithPath: arguments[2])
    let outputDirectory = URL(fileURLWithPath: arguments[3], isDirectory: true)
    let password = readPasswordIfRequested()
    guard let maxDimension = Int(arguments[4]), maxDimension >= 128, maxDimension <= 1024 else {
        fail("El tamaño de miniatura no es válido.")
    }
    let document = openPdf(input, password: password)
    guard document.pageCount > 0 else { fail("El PDF no contiene páginas.") }
    // A line with its number as soon as each page is ready, so the window shows it; one that cannot be drawn is only left out
    for index in 0..<document.pageCount { autoreleasepool {
        guard let page = document.page(at: index) else { return }
        let bounds = page.bounds(for: .mediaBox)
        guard bounds.width > 0, bounds.height > 0 else { return }
        let scale = CGFloat(maxDimension) / max(bounds.width, bounds.height)
        let target = CGSize(width: max(1, bounds.width * scale), height: max(1, bounds.height * scale))
        let image = page.thumbnail(of: target, for: .mediaBox)
        var rect = CGRect(origin: .zero, size: image.size)
        guard let cgImage = image.cgImage(forProposedRect: &rect, context: nil, hints: nil) else { return }
        let bitmap = NSBitmapImageRep(cgImage: cgImage)
        guard let data = bitmap.representation(using: .png, properties: [:]) else { return }
        let targetURL = outputDirectory.appendingPathComponent(String(format: "%06d.png", index + 1))
        do { try data.write(to: targetURL, options: .atomic) }
        catch { fail("No se pudo guardar la miniatura de la página \(index + 1): \(error.localizedDescription)") }
        FileHandle.standardOutput.write(Data("\(index + 1)\n".utf8))
    } }
    exit(0)
}

if arguments.count == 4 && arguments[1] == "--find-pdf-pages" {
    let input = URL(fileURLWithPath: arguments[2])
    let query = arguments[3].trimmingCharacters(in: .whitespacesAndNewlines)
    let password = readPasswordIfRequested()
    guard !query.isEmpty else { fail("Escribe una frase para buscar.") }
    let document = openPdf(input, password: password)
    let pages = Set(document.findString(query, withOptions: .caseInsensitive).flatMap { $0.pages.map { document.index(for: $0) + 1 } }).sorted()
    do {
        let data = try JSONSerialization.data(withJSONObject: pages)
        FileHandle.standardOutput.write(data)
        FileHandle.standardOutput.write(Data([0x0A]))
    } catch { fail("No se pudo serializar el resultado de búsqueda.") }
    exit(0)
}

// ---- «Texto de los PDF»: single pages read, and two PDFs compared by eye. One line of JSON per page, so the app can tell how it goes and stop ----

struct PageReading: Encodable {
    let page: Int
    let pixelWidth: Int
    let pixelHeight: Int
    let rotation: Int
    let lines: [OCRLine]
}
struct PageDifference: Encodable { let page: Int; let different: Double }

func printLine<T: Encodable>(_ value: T) {
    guard let data = try? JSONEncoder().encode(value) else { fail("No se pudo serializar el resultado.") }
    FileHandle.standardOutput.write(data)
    FileHandle.standardOutput.write(Data([0x0A]))
}

func option(_ name: String) -> String? { arguments.first { $0.hasPrefix(name + "=") }.map { String($0.dropFirst(name.count + 1)) } }

func openPlainPdf(_ path: String) -> CGPDFDocument {
    guard let document = CGPDFDocument(URL(fileURLWithPath: path) as CFURL) else { fail("no se puede abrir el PDF") }
    if document.isEncrypted && !document.isUnlocked && !document.unlockWithPassword("") { fail("está protegido con contraseña") }
    return document
}

/// The page as it is displayed: the part of the sheet that is seen (CropBox within MediaBox), turned by its /Rotate and without its annotations,
/// whose words do not belong to the text layer.
func drawPage(_ page: CGPDFPage, width pixelWidth: Int) -> CGImage? {
    let media = page.getBoxRect(.mediaBox), seen = page.getBoxRect(.cropBox).intersection(media)
    let box = seen.isNull || seen.width < 1 || seen.height < 1 ? media : seen
    let turn = ((page.rotationAngle % 360) + 360) % 360
    let shown = turn == 90 || turn == 270 ? CGSize(width: box.height, height: box.width) : box.size
    guard shown.width > 0, shown.height > 0 else { return nil }
    // A very long page (a strip, a plan) is drawn smaller, not refused
    let scale = min(CGFloat(pixelWidth) / shown.width, 8000 / shown.height)
    let width = max(1, Int((shown.width * scale).rounded())), height = max(1, Int((shown.height * scale).rounded()))
    guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                  space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
    context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
    context.fill(CGRect(x: 0, y: 0, width: width, height: height))
    context.interpolationQuality = .high
    context.scaleBy(x: CGFloat(width) / shown.width, y: CGFloat(height) / shown.height)
    switch turn {
    case 90: context.concatenate(CGAffineTransform(a: 0, b: -1, c: 1, d: 0, tx: 0, ty: shown.height))
    case 180: context.concatenate(CGAffineTransform(a: -1, b: 0, c: 0, d: -1, tx: shown.width, ty: shown.height))
    case 270: context.concatenate(CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: shown.width, ty: 0))
    default: break
    }
    context.translateBy(x: -box.minX, y: -box.minY)
    context.clip(to: box)
    context.drawPDFPage(page)
    return context.makeImage()
}

/// A line and its box in dots of the whole picture, from the top.
struct FoundLine { let text: String; let box: CGRect; let cut: Bool }

func wordCount(_ lines: [FoundLine]) -> Int { lines.reduce(0) { $0 + $1.text.split(whereSeparator: \.isWhitespace).count } }

/// Vision fails now and then while another program keeps the neural engine busy, and works a moment later.
func recognizePatiently(_ image: CGImage, languages: [String]) throws -> [VNRecognizedTextObservation] {
    for wait in [0.5, 2.0] {
        if let found = try? recognize(image, languages: languages) { return found }
        Thread.sleep(forTimeInterval: wait)
    }
    return try recognize(image, languages: languages)
}

/// What Vision reads in a part of the picture. «cut»: the line reaches a side of the part that is not a side of the picture, so it may go on.
func readPart(_ image: CGImage, _ part: CGRect, languages: [String]) throws -> [FoundLine] {
    guard let piece = image.cropping(to: part) else { return [] }
    return try recognizePatiently(piece, languages: languages).compactMap { line in
        guard let text = line.topCandidates(1).first?.string else { return nil }
        let b = line.boundingBox
        let box = CGRect(x: part.minX + b.minX * part.width, y: part.minY + (1 - b.maxY) * part.height, width: b.width * part.width, height: b.height * part.height)
        let edge = CGFloat(6)
        let cut = (part.minX > 0 && box.minX < part.minX + edge) || (part.maxX < CGFloat(image.width) && box.maxX > part.maxX - edge)
            || (part.minY > 0 && box.minY < part.minY + edge) || (part.maxY < CGFloat(image.height) && box.maxY > part.maxY - edge)
        return FoundLine(text: text, box: box, cut: cut)
    }
}

/// Vision makes the picture smaller to find the lines, at any size it is given, and in a big page of small print (a newspaper) it misses most of them.
/// So two places of the page are read on their own too: when one finds clearly more, the page is read in overlapping parts and their lines are put together.
func readDense(_ image: CGImage, whole: [FoundLine], languages: [String]) throws -> [FoundLine] {
    let width = CGFloat(image.width), height = CGFloat(image.height)
    // Two places, since one can be an engraving
    let dense = try [CGRect(x: width * 0.08, y: height * 0.08, width: width * 0.45, height: height * 0.28),
                     CGRect(x: width * 0.47, y: height * 0.6, width: width * 0.45, height: height * 0.28)].contains { place in
        let sample = place.integral
        let closer = wordCount(try readPart(image, sample, languages: languages).filter { !$0.cut })
        return closer >= 40 && Double(closer) > Double(wordCount(whole.filter { sample.contains(CGPoint(x: $0.box.midX, y: $0.box.midY)) })) * 1.25
    }
    guard dense else { return whole }

    var candidates = whole
    let across = 3, down = 5
    // Half of each part is in the next one: the line of a column that one cuts is whole in the other
    let partWidth = width * 2 / CGFloat(across + 1), partHeight = height * 1.25 / CGFloat(down)
    for row in 0..<down {
        for column in 0..<across {
            let y = CGFloat(row) * (height - partHeight) / CGFloat(down - 1)
            let part = CGRect(x: CGFloat(column) * partWidth / 2, y: y, width: partWidth, height: partHeight).integral.intersection(CGRect(x: 0, y: 0, width: width, height: height))
            candidates += try readPart(image, part, languages: languages)
        }
    }
    // Vision sometimes joins the lines of two columns: that one goes when the two are there on their own
    let entire = candidates.filter { !$0.cut }
    candidates.removeAll { line in
        let inside = entire.filter { $0.box.width < line.box.width * 0.75 && $0.box.minX > line.box.minX - line.box.height && $0.box.maxX < line.box.maxX + line.box.height
            && abs($0.box.midY - line.box.midY) < line.box.height * 0.5 }
        return inside.contains { a in inside.contains { b in
            b.box.minX >= a.box.maxX && a.box.width + b.box.width > line.box.width * 0.8
        } }
    }
    // Whole lines first, and the longest of those on the same place; a cut one only where there is nothing else
    var kept: [FoundLine] = []
    for line in candidates.sorted(by: { $0.cut != $1.cut ? !$0.cut : $0.text.count > $1.text.count }) {
        let area = line.box.width * line.box.height
        let taken = kept.reduce(CGFloat(0)) { total, other in
            let common = other.box.intersection(line.box)
            return common.isNull ? total : total + common.width * common.height
        }
        if area > 0 && taken < area * 0.35 { kept.append(line) }
    }
    return readingOrder(kept)
}

/// The order in which a page of columns is read: it is cut where hardly any line crosses, first between columns and, where there are none, at the widest
/// gap between lines (under a heading); each piece, again.
func readingOrder(_ lines: [FoundLine], depth: Int = 0) -> [FoundLine] {
    let fromTheTop = { lines.sorted { $0.box.midY < $1.box.midY } }
    guard lines.count > 3, depth < 60 else { return fromTheTop() }

    // Between columns: the place crossed by the fewest lines, with some on both sides
    var best: (x: CGFloat, crossed: Int)?
    let side = max(2, lines.count / 25)
    for x in lines.map({ $0.box.maxX + 1 }) {
        var left = 0, right = 0, crossed = 0
        for line in lines {
            let slack = min(line.box.width * 0.04, line.box.height)
            if line.box.maxX - slack <= x { left += 1 } else if line.box.minX + slack >= x { right += 1 } else { crossed += 1 }
        }
        if left >= side, right >= side, crossed * 33 <= lines.count, crossed < best?.crossed ?? Int.max { best = (x, crossed) }
    }
    if let best {
        return readingOrder(lines.filter { $0.box.midX <= best.x }, depth: depth + 1) + readingOrder(lines.filter { $0.box.midX > best.x }, depth: depth + 1)
    }

    let sorted = fromTheTop()
    var bottom = sorted[0].box.maxY, widest = -CGFloat.infinity, cut = 0
    for index in 1..<sorted.count {
        let gap = sorted[index].box.minY - bottom
        if gap > widest { widest = gap; cut = index }
        bottom = max(bottom, sorted[index].box.maxY)
    }
    guard cut > 0, widest > 0 else { return sorted }
    return readingOrder(Array(sorted[..<cut]), depth: depth + 1) + readingOrder(Array(sorted[cut...]), depth: depth + 1)
}

func writePicture(_ image: CGImage, longest: Int, to path: String) {
    guard let destination = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, "public.jpeg" as CFString, 1, nil) else { return }
    CGImageDestinationAddImage(destination, resized(image, maximumDimension: longest), [kCGImageDestinationLossyCompressionQuality: 0.8] as CFDictionary)
    CGImageDestinationFinalize(destination)
}

func chosenPages(_ count: Int) -> [Int] {
    guard let chosen = option("--pages") else { return Array(1...max(1, count)) }
    return chosen.split(separator: ",").compactMap { Int($0) }.filter { $0 >= 1 && $0 <= count }
}

struct ScanPicture: Encodable { let width: Int; let height: Int; let dpi: Double; let asStored: Bool }

/// An image turned as its EXIF says and reduced to that many dots on its longest side.
func orientedPicture(_ source: CGImageSource, longest: Int) -> CGImage? {
    CGImageSourceCreateThumbnailAtIndex(source, 0, [
        kCGImageSourceCreateThumbnailFromImageAlways: true,
        kCGImageSourceThumbnailMaxPixelSize: max(1, longest),
        kCGImageSourceCreateThumbnailWithTransform: true,
        kCGImageSourceShouldCacheImmediately: true,
    ] as CFDictionary)
}

/// The picture on white as rows of R, G, B from the top, without any padding.
func rgbBytes(_ image: CGImage) -> Data? {
    let width = image.width, height = image.height
    // Our own memory, not the context's: that one goes away with the context
    var dots = [UInt8](repeating: 255, count: width * height * 4)
    let drawn = dots.withUnsafeMutableBytes { buffer -> Bool in
        guard let context = CGContext(data: buffer.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                      space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return false }
        context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        return true
    }
    guard drawn else { return nil }
    // Closed up in place: each dot moves back over the fourth bytes already passed
    for i in 0..<(width * height) {
        dots[i * 3] = dots[i * 4]
        dots[i * 3 + 1] = dots[i * 4 + 1]
        dots[i * 3 + 2] = dots[i * 4 + 2]
    }
    return Data(dots.prefix(width * height * 3))
}

// --scan-pixels <pdf or picture> <output> --turns= (--max-side= | --page= --width=): the page, turned as «rotation» says, as uncompressed R, G, B rows,
// and a line with its size, its resolution (0 = the file does not say; a PDF never does) and whether it is the same way up as the dots of the file
if arguments.count >= 4 && arguments[1] == "--scan-pixels" {
    let path = arguments[2]
    func number(_ name: String, _ fallback: Int) -> Int { option(name).flatMap { Int($0) } ?? fallback }
    var loaded: CGImage? = nil
    var dpi = 0.0
    var asStored = true
    if path.lowercased().hasSuffix(".pdf") {
        loaded = openPlainPdf(path).page(at: max(1, number("--page", 1))).flatMap { drawPage($0, width: min(8000, max(1, number("--width", 2200)))) }
    } else if let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil) {
        // Turned as its EXIF says, as when Vision read it
        loaded = orientedPicture(source, longest: number("--max-side", 4000))
        if let about = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any], let turn = about[kCGImagePropertyOrientation] as? NSNumber {
            asStored = turn.intValue == 1
        }
        // A reduced picture has fewer dots for the same sheet: its resolution drops with it
        if let loaded, let about = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
           let found = about[kCGImagePropertyDPIWidth] as? NSNumber,
           let width = about[kCGImagePropertyPixelWidth] as? NSNumber, let height = about[kCGImagePropertyPixelHeight] as? NSNumber {
            let longest = max(width.doubleValue, height.doubleValue)
            if longest > 0 { dpi = found.doubleValue * Double(max(loaded.width, loaded.height)) / longest }
        }
    }
    guard let picture = loaded else { fail("no se pudo dibujar \(URL(fileURLWithPath: path).lastPathComponent)") }
    let upright = rotated(picture, quarterTurns: number("--turns", 0))
    guard let bytes = rgbBytes(upright) else { fail("no hay memoria para la página") }
    do { try bytes.write(to: URL(fileURLWithPath: arguments[3])) } catch { fail("no se pudo guardar la página: \(error.localizedDescription)") }
    printLine(ScanPicture(width: upright.width, height: upright.height, dpi: dpi, asStored: asStored))
    exit(0)
}

// --read-pages <pdf or picture> --languages= --render-width= [--pages=1,5,9] [--pictures=folder] [--turns=] [--max-side=]: with --turns the page is not
// asked which way up it is; with --max-side a picture is turned as its EXIF says and reduced, as --scan-pixels gives it. Boxes in pixels of the page as displayed, turned «rotation» quarter turns
if arguments.count >= 3 && arguments[1] == "--read-pages" {
    let path = arguments[2]
    let languages = option("--languages")?.split(separator: ",").map(String.init) ?? ["es-ES", "en-US"]
    let width = min(5000, max(1000, option("--render-width").flatMap { Int($0) } ?? 2200))
    let isPdf = path.lowercased().hasSuffix(".pdf")
    let document = isPdf ? openPlainPdf(path) : nil
    for number in chosenPages(document?.numberOfPages ?? 1) {
        autoreleasepool {
            let image: CGImage?
            if let document { image = document.page(at: number).flatMap { drawPage($0, width: width) } }
            else {
                let longest = option("--max-side").flatMap { Int($0) }
                image = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil).flatMap { (source: CGImageSource) -> CGImage? in
                    if let longest { return orientedPicture(source, longest: longest) }
                    return CGImageSourceCreateImageAtIndex(source, 0, nil)
                }
            }
            guard let image else { fail("no se pudo dibujar la página \(number)") }
            do {
                let chosen = option("--turns").flatMap { Int($0) }
                var found = try (chosen ?? 0) != 0 ? [] : recognizePatiently(image, languages: languages)
                let turns = chosen ?? quarterTurnsFromLineDirection(found, width: image.width, height: image.height) ?? 0
                let upright = rotated(image, quarterTurns: turns)
                if turns != 0 { found = try recognizePatiently(upright, languages: languages) }
                let whole = found.compactMap { line -> FoundLine? in
                    guard let text = line.topCandidates(1).first?.string else { return nil }
                    let b = line.boundingBox, w = CGFloat(upright.width), h = CGFloat(upright.height)
                    return FoundLine(text: text, box: CGRect(x: b.minX * w, y: (1 - b.maxY) * h, width: b.width * w, height: b.height * h), cut: false)
                }
                let lines = try readDense(upright, whole: whole, languages: languages)
                    .map { OCRLine(text: $0.text, x: $0.box.minX, y: $0.box.minY, width: $0.box.width, height: $0.box.height) }
                if let folder = option("--pictures") { writePicture(upright, longest: 1600, to: folder + "/\(number).jpg") }
                printLine(PageReading(page: number, pixelWidth: upright.width, pixelHeight: upright.height, rotation: turns, lines: lines))
            } catch { fail("Vision no pudo leer la página \(number): \(error.localizedDescription)") }
        }
    }
    exit(0)
}

func pixels(_ image: CGImage) -> [UInt8]? {
    var bytes = [UInt8](repeating: 0, count: image.width * image.height * 4)
    let drawn = bytes.withUnsafeMutableBytes { buffer -> Bool in
        guard let context = CGContext(data: buffer.baseAddress, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: image.width * 4,
                                      space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return false }
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return true
    }
    return drawn ? bytes : nil
}

/// The share of squares of 4x4 dots that differ clearly. Squares and not dots: PDFsharp rounds the size of a page, which moves its picture by less than a dot.
func difference(_ a: CGImage, _ b: CGImage) -> Double {
    guard a.width == b.width, a.height == b.height, let x = pixels(a), let y = pixels(b) else { return 1 }
    let side = 4, across = a.width / side, down = a.height / side
    var different = 0
    for row in 0..<down {
        for column in 0..<across {
            var apart = 0.0
            for channel in 0..<3 {
                var sum = 0
                for r in 0..<side { for c in 0..<side {
                    let i = ((row * side + r) * a.width + column * side + c) * 4 + channel
                    sum += Int(x[i]) - Int(y[i])
                } }
                apart += Double(abs(sum)) / Double(side * side)
            }
            if apart > 75 { different += 1 }
        }
    }
    return Double(different) / Double(max(1, across * down))
}

// --compare-pdfs <one> <other> [--pages=1,5,9]: how much each page differs to the eye
if arguments.count >= 4 && arguments[1] == "--compare-pdfs" {
    let one = openPlainPdf(arguments[2]), other = openPlainPdf(arguments[3])
    for number in chosenPages(one.numberOfPages) {
        autoreleasepool {
            guard let a = one.page(at: number).flatMap({ drawPage($0, width: 700) }), let b = other.page(at: number).flatMap({ drawPage($0, width: 700) }) else { fail("no se pudo dibujar la página \(number)") }
            printLine(PageDifference(page: number, different: difference(a, b)))
        }
    }
    exit(0)
}

let jsonOutput = arguments.contains("--json")
let password = readPasswordIfRequested()
let languageArgument = arguments.first { $0.hasPrefix("--languages=") }
let languages = languageArgument?.dropFirst("--languages=".count).split(separator: ",").map(String.init) ?? ["es-ES", "en-US"]
let maxPagesArgument = arguments.first { $0.hasPrefix("--max-pages=") }
let maxPages = maxPagesArgument.flatMap { Int($0.dropFirst("--max-pages=".count)) } ?? 0
let renderWidthArgument = arguments.first { $0.hasPrefix("--render-width=") }
let renderWidth = min(5000, max(1000, renderWidthArgument.flatMap { Int($0.dropFirst("--render-width=".count)) } ?? 2200))
let fileArguments = arguments.dropFirst().filter {
    $0 != "--json" && !$0.hasPrefix("--languages=") && !$0.hasPrefix("--max-pages=") && !$0.hasPrefix("--render-width=")
}
guard !fileArguments.isEmpty, !languages.isEmpty, maxPages >= 0 else {
    fail("Uso: AnaquelMacOcr [--json] [--languages=es-ES,en-US,fr-FR] [--max-pages=0] <archivo.pdf|imagen> [más archivos…]")
}

var recognizedPages: [String] = []
var detailedPages: [OCRPage] = []
var unreadablePageCount = 0
for (fileIndex, filePath) in fileArguments.enumerated() {
    let url = URL(fileURLWithPath: filePath)
    let isPDF = url.pathExtension.lowercased() == "pdf"
    let pdfDocument: PDFDocument?
    let pageCount: Int
    if isPDF {
        let document = openPdf(url, password: password)
        guard document.pageCount > 0 else { fail("El PDF no contiene páginas: \(url.lastPathComponent)") }
        pdfDocument = document
        pageCount = maxPages > 0 ? min(document.pageCount, maxPages) : document.pageCount
    } else {
        pdfDocument = nil
        pageCount = 1
    }

    for pageNumber in 0..<pageCount {
        let cgImage: CGImage
        if isPDF {
            guard let page = pdfDocument?.page(at: pageNumber) else { continue }
            let pageBounds = page.bounds(for: .mediaBox)
            let renderHeight = CGFloat(renderWidth) * pageBounds.height / max(1, pageBounds.width)
            let image = page.thumbnail(of: CGSize(width: CGFloat(renderWidth), height: renderHeight), for: .mediaBox)
            var proposedRect = CGRect(origin: .zero, size: image.size)
            guard let rendered = image.cgImage(forProposedRect: &proposedRect, context: nil, hints: nil) else { continue }
            cgImage = rendered
        } else {
            guard let source = CGImageSourceCreateWithURL(url as CFURL, nil),
                  let rendered = CGImageSourceCreateThumbnailAtIndex(source, 0, [
                    kCGImageSourceCreateThumbnailFromImageAlways: true,
                    kCGImageSourceThumbnailMaxPixelSize: 3000,
                    kCGImageSourceCreateThumbnailWithTransform: true,
                    kCGImageSourceShouldCacheImmediately: true,
                  ] as CFDictionary) else {
                if isPDF { fail("ImageIO no pudo representar la página \(pageNumber + 1) de \(url.lastPathComponent)") }
                detailedPages.append(OCRPage(pixelWidth: 0, pixelHeight: 0, text: "", rotation: 0,
                                             sourceIndex: fileIndex, isReadable: false, lines: []))
                unreadablePageCount += 1
                continue
            }
            cgImage = rendered
        }
    var ocrStage = "crear solicitud"
    do {
        var quarterTurns = 0
        var alreadyRead: [VNRecognizedTextObservation]? = nil
        if !isPDF {
            ocrStage = "detectar orientación de escaneo"
            quarterTurns = try detectQuarterTurn(cgImage, languages: languages)
        } else {
            // PDF pages scanned sideways or upside down (Anaquel 1.24.4): read as shown and, if the lines run another way,
            // read again turned upright so the text layer of «OCR a PDF» lines up with the page shown upright
            ocrStage = "detectar orientación de la página"
            let first = try recognizePatiently(cgImage, languages: languages)
            quarterTurns = quarterTurnsFromLineDirection(first, width: cgImage.width, height: cgImage.height) ?? 0
            if quarterTurns == 0 { alreadyRead = first }
        }
        let recognitionImage = rotated(cgImage, quarterTurns: quarterTurns)
        let observations: [VNRecognizedTextObservation]
        if let alreadyRead {
            observations = alreadyRead
        } else {
            ocrStage = "ejecutar Vision"
            observations = try recognizePatiently(recognitionImage, languages: languages)
        }
        ocrStage = "leer resultados"
        let lines = observations.compactMap { observation -> OCRLine? in
            guard let text = observation.topCandidates(1).first?.string else { return nil }
            let box = observation.boundingBox
            return OCRLine(text: text, x: box.minX * Double(recognitionImage.width), y: (1 - box.maxY) * Double(recognitionImage.height),
                           width: box.width * Double(recognitionImage.width), height: box.height * Double(recognitionImage.height))
        }
        let pageText = lines.map(\.text).joined(separator: "\n")
        if !pageText.isEmpty { recognizedPages.append(pageText) }
        detailedPages.append(OCRPage(pixelWidth: recognitionImage.width, pixelHeight: recognitionImage.height,
                                     text: pageText, rotation: quarterTurns, sourceIndex: isPDF ? pageNumber : fileIndex,
                                     isReadable: true, lines: lines))
        } catch {
            let nsError = error as NSError
            let reason = nsError.localizedFailureReason.map { "; \($0)" } ?? ""
            let recovery = nsError.localizedRecoverySuggestion.map { "; \($0)" } ?? ""
            if !isPDF {
                detailedPages.append(OCRPage(pixelWidth: 0, pixelHeight: 0, text: "", rotation: 0,
                                             sourceIndex: fileIndex, isReadable: false, lines: []))
                unreadablePageCount += 1
                fputs("OCR omitió la imagen ilegible \(url.lastPathComponent): \(nsError.localizedDescription)\(reason)\(recovery)\n", stderr)
                continue
            }
            fail("Error OCR en \(url.lastPathComponent), página \(pageNumber + 1), al \(ocrStage) [\(nsError.domain) \(nsError.code)]: \(nsError.localizedDescription)\(reason)\(recovery)")
        }
    }
}
if jsonOutput {
    do {
        let data = try JSONEncoder().encode(OCRDocument(pages: detailedPages, unreadablePages: unreadablePageCount))
        FileHandle.standardOutput.write(data)
        FileHandle.standardOutput.write(Data([0x0A]))
    } catch { fail("No se pudo serializar el resultado: \(error.localizedDescription)") }
} else {
    print(recognizedPages.joined(separator: "\n\n"))
}
