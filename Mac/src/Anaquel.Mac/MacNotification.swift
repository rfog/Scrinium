import Foundation
import UserNotifications

private func copyError(_ message: String, to buffer: UnsafeMutablePointer<CChar>?, capacity: Int) {
    guard let buffer, capacity > 0 else { return }
    let bytes = Array(message.utf8.prefix(capacity - 1))
    for (index, byte) in bytes.enumerated() { buffer[index] = CChar(bitPattern: byte) }
    buffer[bytes.count] = 0
}

/// Sends from the ScriniumMac process so UserNotifications uses the app bundle's
/// registered identity. A loose command-line child cannot request authorization
/// reliably on macOS and may fail with “Couldn’t communicate with a helper app”.
@_cdecl("AnaquelMacSendNotification")
public func anaquelMacSendNotification(
    _ titlePointer: UnsafePointer<CChar>?,
    _ subtitlePointer: UnsafePointer<CChar>?,
    _ bodyPointer: UnsafePointer<CChar>?,
    _ errorBuffer: UnsafeMutablePointer<CChar>?,
    _ errorCapacity: Int
) -> Int32 {
    guard let titlePointer, let subtitlePointer, let bodyPointer else {
        copyError("Faltan datos para la notificación.", to: errorBuffer, capacity: errorCapacity)
        return 10
    }

    let title = String(cString: titlePointer)
    let subtitle = String(cString: subtitlePointer)
    let body = String(cString: bodyPointer)

    let completed = DispatchSemaphore(value: 0)
    let resultLock = NSLock()
    var result: Int32 = 0
    var errorMessage = ""

    func finish(_ code: Int32, _ message: String = "") {
        resultLock.lock()
        result = code
        errorMessage = message
        resultLock.unlock()
        completed.signal()
    }

    DispatchQueue.main.async {
        let center = UNUserNotificationCenter.current()
        let content = UNMutableNotificationContent()
        content.title = title
        content.subtitle = subtitle
        content.body = body
        let request = UNNotificationRequest(
            identifier: "ScriniumMac.\(UUID().uuidString)", content: content, trigger: nil)

        func enqueue() {
            center.add(request) { error in
                if let error { finish(13, "No se pudo programar la notificación: \(error.localizedDescription)") }
                else { finish(0) }
            }
        }

        center.getNotificationSettings { settings in
            switch settings.authorizationStatus {
            case .authorized, .provisional, .ephemeral:
                enqueue()
            case .notDetermined:
                center.requestAuthorization(options: [.alert]) { granted, error in
                    if let error {
                        let nativeError = error as NSError
                        if nativeError.domain == "UNErrorDomain" && nativeError.code == 1 {
                            finish(14, "macOS exige una firma de código para UserNotifications. Vuelve a publicar la .app con scripts/publish-macos-app.sh.")
                        } else {
                            finish(14, "No se pudo solicitar permiso para notificaciones: \(error.localizedDescription) [\(nativeError.domain) \(nativeError.code)]")
                        }
                    }
                    else if granted { enqueue() }
                    else { finish(12, "El usuario no autorizó las notificaciones de Anaquel.") }
                }
            case .denied:
                finish(11, "Las notificaciones de Anaquel están desactivadas en Ajustes del Sistema.")
            @unknown default:
                finish(15, "macOS devolvió un estado de autorización desconocido.")
            }
        }
    }

    guard completed.wait(timeout: .now() + 24) == .success else {
        copyError("macOS no completó el permiso o el envío de la notificación en 24 segundos.",
                  to: errorBuffer, capacity: errorCapacity)
        return 16
    }

    resultLock.lock()
    let finalResult = result
    let finalError = errorMessage
    resultLock.unlock()
    copyError(finalError, to: errorBuffer, capacity: errorCapacity)
    return finalResult
}

/// Reads the current authorization state without displaying a permission prompt.
/// Status values are encoded as 100 + UNAuthorizationStatus.rawValue.
@_cdecl("AnaquelMacGetNotificationAuthorizationStatus")
public func anaquelMacGetNotificationAuthorizationStatus(
    _ errorBuffer: UnsafeMutablePointer<CChar>?,
    _ errorCapacity: Int
) -> Int32 {
    let completed = DispatchSemaphore(value: 0)
    let resultLock = NSLock()
    var result: Int32 = 16

    DispatchQueue.main.async {
        UNUserNotificationCenter.current().getNotificationSettings { settings in
            resultLock.lock()
            result = 100 + Int32(settings.authorizationStatus.rawValue)
            resultLock.unlock()
            completed.signal()
        }
    }

    guard completed.wait(timeout: .now() + 5) == .success else {
        copyError("macOS no devolvió el estado de notificaciones en cinco segundos.",
                  to: errorBuffer, capacity: errorCapacity)
        return 16
    }

    resultLock.lock()
    let finalResult = result
    resultLock.unlock()
    return finalResult
}
