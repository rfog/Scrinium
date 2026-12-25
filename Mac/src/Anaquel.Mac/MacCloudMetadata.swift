import Foundation
import Darwin

func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(2)
}

func requiresExplicitDownload(_ status: URLUbiquitousItemDownloadingStatus?) -> Bool {
    status != .current
}

func isDataless(_ flags: UInt32) -> Bool {
    flags & UInt32(bitPattern: SF_DATALESS) != 0
}

#if TESTING
if CommandLine.arguments.contains("--contract-download-statuses") {
    let results = [
        "current": requiresExplicitDownload(.current),
        "downloaded": requiresExplicitDownload(.downloaded),
        "notDownloaded": requiresExplicitDownload(.notDownloaded),
        "unknown": requiresExplicitDownload(nil),
    ]
    guard let data = try? JSONSerialization.data(withJSONObject: results),
          let json = String(data: data, encoding: .utf8) else {
        fail("No se pudieron serializar los estados sintéticos de iCloud.")
    }
    print(json)
    exit(0)
}

if CommandLine.arguments.contains("--contract-dataless-flags") {
    let mask = UInt32(bitPattern: SF_DATALESS)
    let results = [
        "local": isDataless(0),
        "dataless": isDataless(mask),
        "otherFlags": isDataless(0x00008000),
        "combined": isDataless(mask | 0x00008000),
    ]
    guard let data = try? JSONSerialization.data(withJSONObject: results),
          let json = String(data: data, encoding: .utf8) else {
        fail("No se pudieron serializar las marcas sintéticas de File Provider.")
    }
    print(json)
    exit(0)
}
#endif

let input = FileHandle.standardInput.readDataToEndOfFile()
guard let paths = try? JSONDecoder().decode([String].self, from: input) else {
    fail("No se pudo leer la lista de rutas iCloud.")
}

var pending: [String] = []
for path in paths {
    let url = URL(fileURLWithPath: path)
    var fileInfo = stat()
    let statResult = path.withCString { lstat($0, &fileInfo) }
    guard statResult == 0 else {
        // Enumeration can race deletion. Keep an existing item name-only if its
        // metadata disappeared or became inaccessible, but never read its bytes.
        if FileManager.default.fileExists(atPath: path) { pending.append(path) }
        continue
    }
    if isDataless(fileInfo.st_flags) {
        pending.append(path)
        continue
    }

    let values: URLResourceValues
    do {
        values = try url.resourceValues(forKeys: [.isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey])
    } catch {
        // A path may disappear after enumeration. Drop stale paths, but keep an existing item name-only when its
        // download state is unknown so the index never opens bytes that might still be remote.
        if FileManager.default.fileExists(atPath: path) { pending.append(path) }
        continue
    }
    guard values.isUbiquitousItem == true else { continue }
    let status = values.ubiquitousItemDownloadingStatus
    if requiresExplicitDownload(status) {
        // Both stale local copies (.downloaded) and unknown/incomplete states stay name-only. Opening a stale copy could index text
        // that no longer matches the latest version known to iCloud, or trigger an unintended hydration.
        pending.append(path)
    }
}

do {
    let data = try JSONEncoder().encode(pending)
    FileHandle.standardOutput.write(data)
    FileHandle.standardOutput.write(Data([0x0A]))
} catch {
    fail("No se pudo serializar el estado iCloud.")
}
