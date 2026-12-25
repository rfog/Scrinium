// Records the microphone to a 16 kHz mono 16-bit WAV (what Whisper reads) for Anaquel's audio notes.
// Usage: AnaquelMacAudioRecorder <output.wav>
// stdout, one line each: "ready" once recording, "level <0..1>" every 0.1 s, "done" when saved, "error <reason>" on failure.
// stdin commands: "pause" and "resume" (the same file goes on); "stop" saves and exits; "discard" deletes and exits. A closed stdin (the app went away) saves and exits.
import AVFoundation
import Foundation

setvbuf(stdout, nil, _IOLBF, 0)

func fail(_ reason: String) -> Never {
    print("error \(reason)")
    exit(1)
}

guard CommandLine.arguments.count == 2 else { fail("uso: AnaquelMacAudioRecorder <salida.wav>") }
let output = URL(fileURLWithPath: CommandLine.arguments[1])

// The permission is asked for (and remembered) on behalf of the app that started this helper
var granted = false
switch AVCaptureDevice.authorizationStatus(for: .audio) {
case .authorized:
    granted = true
case .notDetermined:
    let answered = DispatchSemaphore(value: 0)
    AVCaptureDevice.requestAccess(for: .audio) { allowed in
        granted = allowed
        answered.signal()
    }
    answered.wait()
default:
    granted = false
}
guard granted else { fail("denied") }

let settings: [String: Any] = [
    AVFormatIDKey: kAudioFormatLinearPCM,
    AVSampleRateKey: 16000,
    AVNumberOfChannelsKey: 1,
    AVLinearPCMBitDepthKey: 16,
    AVLinearPCMIsFloatKey: false,
    AVLinearPCMIsBigEndianKey: false,
]
let recorder: AVAudioRecorder
do { recorder = try AVAudioRecorder(url: output, settings: settings) } catch { fail("recorder \(error.localizedDescription)") }
recorder.isMeteringEnabled = true
guard recorder.record() else { fail("record") }
print("ready")

let meter = DispatchSource.makeTimerSource(queue: .main)
meter.schedule(deadline: .now() + 0.1, repeating: 0.1)
meter.setEventHandler {
    recorder.updateMeters()
    let level = pow(10.0, Double(recorder.averagePower(forChannel: 0)) / 20.0)
    print(String(format: "level %.4f", min(1.0, max(0.0, level))))
}
meter.resume()

func finish(keep: Bool) {
    meter.cancel()
    recorder.stop()
    if keep { print("done") } else { recorder.deleteRecording() }
    exit(0)
}

DispatchQueue.global().async {
    while let line = readLine() {
        let command = line.trimmingCharacters(in: .whitespacesAndNewlines)
        if command == "stop" { DispatchQueue.main.async { finish(keep: true) } }
        else if command == "pause" { DispatchQueue.main.async { recorder.pause() } }
        else if command == "resume" { DispatchQueue.main.async { if !recorder.record() { fail("record") } } }
        else if command == "discard" { DispatchQueue.main.async { finish(keep: false) } }
    }
    DispatchQueue.main.async { finish(keep: true) }
}

dispatchMain()
