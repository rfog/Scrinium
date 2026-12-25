import Foundation
import CryptoKit

struct Request: Decodable {
    let operation: String
    let path: String
    let data: String?
    let checkExpected: Bool?
    let expectedExists: Bool?
    let expectedData: String?
    var stagingPath: String?
    var expectedSha256: String?
}

struct Response: Encodable {
    let success: Bool
    var missing: Bool? = nil
    var conflict: Bool? = nil
    var data: String? = nil
    var error: String? = nil
}

func emit(_ response: Response, exitCode: Int32 = 0) -> Never {
    do {
        let bytes = try JSONEncoder().encode(response)
        FileHandle.standardOutput.write(bytes)
        FileHandle.standardOutput.write(Data([0x0A]))
    } catch {
        FileHandle.standardError.write(Data(("No se pudo codificar la respuesta: \(error)\n").utf8))
    }
    exit(exitCode)
}

func isMissing(_ error: Error) -> Bool {
    let value = error as NSError
    return (value.domain == NSCocoaErrorDomain && value.code == NSFileReadNoSuchFileError) ||
        (value.domain == NSPOSIXErrorDomain && value.code == Int(ENOENT))
}

guard let requestData = try? FileHandle.standardInput.readToEnd(),
      let request = try? JSONDecoder().decode(Request.self, from: requestData),
      request.path.hasPrefix("/") else {
    emit(Response(success: false, error: "Solicitud de acceso compartido no válida."), exitCode: 2)
}

let url = URL(fileURLWithPath: request.path)
let coordinator = NSFileCoordinator(filePresenter: nil)
var coordinationError: NSError?
var operationError: Error?

switch request.operation {
case "read":
    var bytes: Data?
    coordinator.coordinate(readingItemAt: url, options: [], error: &coordinationError) { coordinatedURL in
        do { bytes = try Data(contentsOf: coordinatedURL) }
        catch { operationError = error }
    }
    if let error = coordinationError ?? operationError {
        if isMissing(error) { emit(Response(success: true, missing: true)) }
        emit(Response(success: false, error: error.localizedDescription), exitCode: 1)
    }
    guard let bytes else { emit(Response(success: true, missing: true)) }
    emit(Response(success: true, data: bytes.base64EncodedString()))

case "write":
    guard let encoded = request.data, let bytes = Data(base64Encoded: encoded) else {
        emit(Response(success: false, error: "El contenido compartido no está codificado correctamente."), exitCode: 2)
    }
    let checkExpected = request.checkExpected == true
    let expectedExists = request.expectedExists == true
    let expectedBytes: Data?
    if let encodedExpected = request.expectedData {
        guard let decoded = Data(base64Encoded: encodedExpected) else {
            emit(Response(success: false, error: "La revisión esperada no está codificada correctamente."), exitCode: 2)
        }
        expectedBytes = decoded
    } else {
        expectedBytes = nil
    }

    var conflict = false
    coordinator.coordinate(writingItemAt: url, options: [.forReplacing], error: &coordinationError) { coordinatedURL in
        do {
            var current: Data?
            do { current = try Data(contentsOf: coordinatedURL) }
            catch where isMissing(error) { current = nil }
            if checkExpected && ((current != nil) != expectedExists || current != expectedBytes) {
                conflict = true
                return
            }
            try bytes.write(to: coordinatedURL, options: .atomic)
        } catch { operationError = error }
    }
    if conflict { emit(Response(success: false, conflict: true)) }
    if let error = coordinationError ?? operationError {
        emit(Response(success: false, error: error.localizedDescription), exitCode: 1)
    }
    emit(Response(success: true))

case "replaceFile":
    guard let stagingPath = request.stagingPath, stagingPath.hasPrefix("/"),
          let expectedSha256 = request.expectedSha256, expectedSha256.count == 64,
          expectedSha256.allSatisfy({ $0.isHexDigit }) else {
        emit(Response(success: false, error: "La solicitud de reemplazo coordinado no es válida."), exitCode: 2)
    }
    let stagingURL = URL(fileURLWithPath: stagingPath).standardizedFileURL
    guard stagingURL.deletingLastPathComponent() == url.standardizedFileURL.deletingLastPathComponent(),
          stagingURL != url.standardizedFileURL else {
        emit(Response(success: false, error: "El PDF temporal debe compartir carpeta con el original."), exitCode: 2)
    }
    var conflict = false
    coordinator.coordinate(writingItemAt: url, options: [.forReplacing], error: &coordinationError) { coordinatedURL in
        do {
            let targetValues = try coordinatedURL.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
            let stagingValues = try stagingURL.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
            guard targetValues.isRegularFile == true, targetValues.isSymbolicLink != true,
                  stagingValues.isRegularFile == true, stagingValues.isSymbolicLink != true else {
                throw NSError(domain: "AnaquelMacSharedFileAccess", code: 3,
                    userInfo: [NSLocalizedDescriptionKey: "El original y el PDF temporal deben ser archivos normales, no enlaces."])
            }
            let current = try Data(contentsOf: coordinatedURL, options: [.mappedIfSafe])
            let digest = SHA256.hash(data: current).map { String(format: "%02x", $0) }.joined()
            guard digest.caseInsensitiveCompare(expectedSha256) == .orderedSame else {
                conflict = true
                return
            }
            _ = try FileManager.default.replaceItemAt(coordinatedURL, withItemAt: stagingURL,
                backupItemName: nil, options: [.usingNewMetadataOnly])
        } catch { operationError = error }
    }
    if conflict { emit(Response(success: false, conflict: true)) }
    if let error = coordinationError ?? operationError {
        emit(Response(success: false, error: error.localizedDescription), exitCode: 1)
    }
    emit(Response(success: true))

default:
    emit(Response(success: false, error: "Operación de acceso compartido desconocida."), exitCode: 2)
}
