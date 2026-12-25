import Foundation

guard CommandLine.arguments.count == 2 else {
    fputs("Se esperaba una única ruta.\n", stderr)
    exit(64)
}

let source = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: false)
do {
    try FileManager.default.trashItem(at: source, resultingItemURL: nil)
} catch {
    fputs("No se pudo enviar el elemento a la Papelera de macOS: \(error.localizedDescription)\n", stderr)
    exit(1)
}
