import AppKit
import Foundation

if CommandLine.arguments.contains("--test-render") {
    let passed = LiveAppRoute.sampleCheck()
    print(passed ? "Stereo gain fixture passed." : "Stereo gain fixture failed.")
    exit(passed ? 0 : 1)
} else if CommandLine.arguments.contains("--inspect") {
    // Read-only runtime smoke check; no audio samples or app names are printed.
    do {
        let devices = try CoreAudioState.outputs()
        let current = CoreAudioState.defaultOutput
        let level = current.map(CoreAudioState.level) ?? .unknown
        let count = MainActor.assumeIsolated { (try? CoreAudioState.applications().count) ?? 0 }
        print("Outputs: \(devices.count); default present: \(current != nil); volume controllable: \(level.canSetVolume); mute controllable: \(level.canSetMute); active audio apps: \(count)")
    } catch {
        fputs("Core Audio inspection failed: \(error.localizedDescription)\n", stderr)
        exit(1)
    }
} else {
    MixerApp.main()
}
