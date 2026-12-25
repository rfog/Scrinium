import AppKit
import Foundation

private struct PasteboardSnapshot: Codable {
    var changeCount: Int
    var items: [[String: Data]]
}

private enum SnapshotError: Error, CustomStringConvertible {
    case unreadable(String)
    case tooLarge
    case invalidData
    case writeFailed(String)

    var description: String {
        switch self {
        case .unreadable(let type): return "No se pudo conservar el formato del portapapeles: \(type)"
        case .tooLarge: return "El portapapeles supera el límite temporal de 48 MB; no se ha cambiado."
        case .invalidData: return "La copia temporal del portapapeles no es válida."
        case .writeFailed(let stage): return "macOS no pudo escribir el portapapeles de contrato (\(stage))."
        }
    }
}

private func snapshot(_ pasteboard: NSPasteboard) throws -> PasteboardSnapshot {
    let sourceItems = pasteboard.pasteboardItems ?? []
    guard sourceItems.count <= 1024 else { throw SnapshotError.tooLarge }
    var totalBytes = 0
    var items: [[String: Data]] = []
    for sourceItem in sourceItems {
        guard sourceItem.types.count <= 256 else { throw SnapshotError.tooLarge }
        var values: [String: Data] = [:]
        for type in sourceItem.types {
            guard let data = sourceItem.data(forType: type) else { throw SnapshotError.unreadable(type.rawValue) }
            totalBytes += data.count
            guard totalBytes <= 48 * 1024 * 1024 else { throw SnapshotError.tooLarge }
            values[type.rawValue] = data
        }
        items.append(values)
    }
    return PasteboardSnapshot(changeCount: pasteboard.changeCount, items: items)
}

private func restore(_ value: PasteboardSnapshot, to pasteboard: NSPasteboard) throws {
    var totalBytes = 0
    var restoredItems: [NSPasteboardItem] = []
    for values in value.items {
        let item = NSPasteboardItem()
        for (name, data) in values {
            totalBytes += data.count
            guard totalBytes <= 48 * 1024 * 1024 else { throw SnapshotError.tooLarge }
            item.setData(data, forType: NSPasteboard.PasteboardType(rawValue: name))
        }
        restoredItems.append(item)
    }
    pasteboard.clearContents()
    if !restoredItems.isEmpty && !pasteboard.writeObjects(restoredItems) { throw SnapshotError.writeFailed("restore") }
}

private func restoreIfUnchanged(_ value: PasteboardSnapshot, to pasteboard: NSPasteboard, expectedGeneration: Int) throws -> Bool {
    guard pasteboard.changeCount == expectedGeneration else { return false }
    try restore(value, to: pasteboard)
    return true
}

private func writeSnapshot(_ value: PasteboardSnapshot) throws {
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.sortedKeys]
    FileHandle.standardOutput.write(try encoder.encode(value))
    FileHandle.standardOutput.write(Data([0x0A]))
}

private func fail(_ error: Error) -> Never {
    FileHandle.standardError.write(Data((String(describing: error) + "\n").utf8))
    exit(2)
}

private func contract(on pasteboard: NSPasteboard) throws {
    defer { pasteboard.releaseGlobally() }
    try writeSyntheticFixture(to: pasteboard)
    let before = try snapshot(pasteboard)

    pasteboard.clearContents()
    let replacement = NSPasteboardItem()
    replacement.setString("selección sintética nueva", forType: .string)
    guard pasteboard.writeObjects([replacement]) else { throw SnapshotError.writeFailed("replacement") }
    let capturedGeneration = pasteboard.changeCount
    guard try restoreIfUnchanged(before, to: pasteboard, expectedGeneration: capturedGeneration) else {
        throw SnapshotError.writeFailed("restore generation")
    }
    let restored = try snapshot(pasteboard)
    guard restored.items == before.items else { throw SnapshotError.writeFailed("comparison") }

    pasteboard.clearContents()
    let newer = NSPasteboardItem()
    newer.setString("portapapeles posterior", forType: .string)
    guard pasteboard.writeObjects([newer]) else { throw SnapshotError.writeFailed("newer") }
    let newerState = try snapshot(pasteboard)
    guard pasteboard.changeCount != capturedGeneration else { throw SnapshotError.writeFailed("generation") }
    // A later user copy must be left alone; the production helper performs this generation check.
    guard try !restoreIfUnchanged(before, to: pasteboard, expectedGeneration: capturedGeneration) else {
        throw SnapshotError.writeFailed("generation guard")
    }
    guard newerState.items.count == 1, newerState.items != before.items else {
        throw SnapshotError.writeFailed("newer comparison")
    }
    let unchangedNewerState = try snapshot(pasteboard)
    guard unchangedNewerState.items == newerState.items else { throw SnapshotError.writeFailed("newer preservation") }
    print("PasteboardSnapshot=all-formats-and-items-restored; newer-generation-preserved; SyntheticOnly=True")
}

private func writeSyntheticFixture(to pasteboard: NSPasteboard) throws {
    pasteboard.clearContents()
    let original = NSPasteboardItem()
    original.setString("contenido sintético original", forType: .string)
    original.setData(Data("marcador-rico".utf8), forType: NSPasteboard.PasteboardType(rawValue: "com.anaquel.synthetic-rich"))
    let second = NSPasteboardItem()
    second.setData(Data([0, 1, 2, 255]), forType: NSPasteboard.PasteboardType(rawValue: "com.anaquel.synthetic-binary"))
    guard pasteboard.writeObjects([original, second]) else { throw SnapshotError.writeFailed("fixture") }
}

private func writeSyntheticReplacement(to pasteboard: NSPasteboard) throws {
    pasteboard.clearContents()
    let replacement = NSPasteboardItem()
    replacement.setString("copia sintética posterior", forType: .string)
    guard pasteboard.writeObjects([replacement]) else { throw SnapshotError.writeFailed("replacement") }
}

private func verifySyntheticFixture(on pasteboard: NSPasteboard) throws {
    let value = try snapshot(pasteboard)
    guard value.items.count == 2,
          value.items[0][NSPasteboard.PasteboardType.string.rawValue] == Data("contenido sintético original".utf8),
          value.items[0]["com.anaquel.synthetic-rich"] == Data("marcador-rico".utf8),
          value.items[1]["com.anaquel.synthetic-binary"] == Data([0, 1, 2, 255]) else {
        throw SnapshotError.writeFailed("service fixture verification")
    }
}

private func verifySyntheticReplacement(on pasteboard: NSPasteboard) throws {
    guard pasteboard.pasteboardItems?.count == 1,
          pasteboard.pasteboardItems?.first?.string(forType: .string) == "copia sintética posterior" else {
        throw SnapshotError.writeFailed("service newer-copy verification")
    }
}

var arguments = Array(CommandLine.arguments.dropFirst())
do {
    if arguments == ["--contract"] {
        let privatePasteboard = NSPasteboard(name: NSPasteboard.Name("AnaquelMacClipboardContract-\(UUID().uuidString)"))
        try contract(on: privatePasteboard)
        exit(0)
    }
    var pasteboard = NSPasteboard.general
    if arguments.count >= 3, arguments[0] == "--named-pasteboard" {
        guard !arguments[1].isEmpty else { throw SnapshotError.invalidData }
        pasteboard = NSPasteboard(name: NSPasteboard.Name(rawValue: arguments[1]))
        arguments.removeFirst(2)
    }
    if arguments == ["--seed-contract"] {
        try writeSyntheticFixture(to: pasteboard)
    } else if arguments == ["--replace-contract"] {
        try writeSyntheticReplacement(to: pasteboard)
    } else if arguments == ["--assert-fixture-restored"] {
        try verifySyntheticFixture(on: pasteboard)
    } else if arguments == ["--assert-replacement-preserved"] {
        try verifySyntheticReplacement(on: pasteboard)
    } else if arguments == ["--release-contract"] {
        pasteboard.releaseGlobally()
    } else if arguments == ["snapshot"] {
        try writeSnapshot(snapshot(pasteboard))
    } else if arguments.count == 2, arguments[0] == "restore-if-generation",
              let expected = Int(arguments[1]) {
        let data = FileHandle.standardInput.readDataToEndOfFile()
        let value = try JSONDecoder().decode(PasteboardSnapshot.self, from: data)
        if try restoreIfUnchanged(value, to: pasteboard, expectedGeneration: expected) { print("restored") }
        else { print("preserved") }
    } else if arguments == ["generation"] {
        print(pasteboard.changeCount)
    } else {
        fail(SnapshotError.invalidData)
    }
} catch { fail(error) }
