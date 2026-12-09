import AudioToolbox
import CoreAudio
import Darwin
import Foundation
import Synchronization

private final class RenderState: @unchecked Sendable {
    let gain = Atomic<UInt32>(Float(1).bitPattern)
    let blocks = Atomic<UInt64>(0)
    let signal = Atomic<Bool>(false)
    let unsupported = Atomic<Bool>(false)
}

/// One temporary, opt-in Core Audio route. All lifecycle operations run on the main thread.
final class LiveAppRoute {
    let processID: AudioObjectID
    let outputID: AudioObjectID
    private let state = RenderState()
    private var tap: AudioObjectID = 0
    private var aggregate: AudioObjectID = 0
    private var proc: AudioDeviceIOProcID?
    private var started = false
    private var lastBlocks: UInt64 = 0
    private var lastCallbackAt = ContinuousClock.now
    private let startedAt = ContinuousClock.now

    init(processID: AudioObjectID, outputID: AudioObjectID) throws {
        self.processID = processID
        self.outputID = outputID
        do {
            try open()
        } catch {
            stop()
            throw error
        }
    }

    private func open() throws {
        guard CoreAudioState.defaultOutput == outputID,
              let uid = CoreAudioState.string(outputID, kAudioDevicePropertyDeviceUID) else {
            throw RouteError("The default playback device changed. Refresh and retry.")
        }
        // Reject duplex units before even creating an aggregate. Never open a microphone stream.
        var inputAddress = CoreAudioState.property(kAudioDevicePropertyStreams, kAudioDevicePropertyScopeInput)
        let inputStreams = AudioObjectHasProperty(outputID, &inputAddress) ? try CoreAudioState.ids(outputID, inputAddress) : []
        guard inputStreams.isEmpty else {
            throw RouteError("Experimental routing needs an output-only device. This device also exposes an input.")
        }

        let description = CATapDescription(stereoMixdownOfProcesses: [processID])
        description.name = "Audio Mixer live process"
        description.isPrivate = true
        // Unlike .muted, normal audio returns when the tap is no longer actively read.
        description.muteBehavior = .mutedWhenTapped
        try check(AudioHardwareCreateProcessTap(description, &tap), "Could not start the process tap")
        let config: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Audio Mixer private route",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceMainSubDeviceKey: uid,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: uid]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapUIDKey: description.uuid.uuidString, kAudioSubTapDriftCompensationKey: true]]
        ]
        try check(AudioHardwareCreateAggregateDevice(config as CFDictionary, &aggregate), "Could not create the private audio route")

        let inputs = try CoreAudioState.ids(aggregate, CoreAudioState.property(kAudioDevicePropertyStreams, kAudioDevicePropertyScopeInput))
        let outputs = try CoreAudioState.ids(aggregate, CoreAudioState.property(kAudioDevicePropertyStreams, CoreAudioState.output))
        let inFormat = try format(tap, kAudioTapPropertyFormat)
        guard inputs.count == 1, (1...2).contains(outputs.count), inFormat.mChannelsPerFrame == 2,
              inFormat.mSampleRate > 0 else {
            throw RouteError("The device does not offer a single stereo tap and compatible output streams.")
        }
        let outputFormats = try outputs.map { try format($0, kAudioStreamPropertyVirtualFormat) }
        guard outputFormats.reduce(0, { $0 + Int($1.mChannelsPerFrame) }) == 2,
              outputFormats.allSatisfy({ abs($0.mSampleRate - inFormat.mSampleRate) < 0.01 }) else {
            throw RouteError("The tap and playback device need the same sample rate and stereo output.")
        }

        let render = state
        var token: AudioDeviceIOProcID?
        try check(AudioDeviceCreateIOProcIDWithBlock(&token, aggregate, nil) { _, input, _, output, _ in
            let inputs = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
            let outputs = UnsafeMutableAudioBufferListPointer(output)
            let scalar = Float(bitPattern: render.gain.load(ordering: .relaxed))
            var foundSignal = false
            if !Self.renderStereo(inputs: inputs, outputs: outputs, gain: scalar, signal: &foundSignal) {
                for buffer in outputs {
                    if let data = buffer.mData { memset(data, 0, Int(buffer.mDataByteSize)) }
                }
                render.unsupported.store(true, ordering: .relaxed)
                return
            }
            if foundSignal { render.signal.store(true, ordering: .relaxed) }
            _ = render.blocks.wrappingAdd(1, ordering: .relaxed)
        }, "Could not install the playback callback")
        guard let token else { throw RouteError("Core Audio returned no playback callback.") }
        proc = token
        try check(AudioDeviceStart(aggregate, token), "Could not start the private route; check macOS system-audio permission")
        started = true
    }

    private func format(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) throws -> AudioStreamBasicDescription {
        guard let asbd = CoreAudioState.get(object, CoreAudioState.property(selector), initial: AudioStreamBasicDescription()),
              asbd.mFormatID == kAudioFormatLinearPCM,
              asbd.mFormatFlags & kAudioFormatFlagIsFloat != 0,
              asbd.mFormatFlags & kAudioFormatFlagIsBigEndian == 0,
              asbd.mBitsPerChannel == 32 else {
            throw RouteError("The experimental route requires native-endian, 32-bit floating-point PCM.")
        }
        return asbd
    }

    deinit { stop() }

    func stop() {
        if let proc {
            // Call stop even if start failed: the HAL may have partially started the device.
            _ = AudioDeviceStop(aggregate, proc)
            _ = AudioDeviceDestroyIOProcID(aggregate, proc)
            self.proc = nil
        }
        if aggregate != 0 { _ = AudioHardwareDestroyAggregateDevice(aggregate); aggregate = 0 }
        if tap != 0 { _ = AudioHardwareDestroyProcessTap(tap); tap = 0 }
        started = false
    }

    func setGain(_ value: Double) {
        state.gain.store(Float(max(0, min(1, value))).bitPattern, ordering: .relaxed)
    }

    var hasSignal: Bool { state.signal.load(ordering: .relaxed) }

    func failure(at now: ContinuousClock.Instant = .now) -> String? {
        guard started else { return "The private playback route is not active." }
        if state.unsupported.load(ordering: .relaxed) {
            return "The device changed to an unsupported buffer format. Normal audio is restored."
        }
        let blocks = state.blocks.load(ordering: .relaxed)
        if blocks != lastBlocks {
            lastBlocks = blocks
            lastCallbackAt = now
        }
        if lastCallbackAt.duration(to: now) > .seconds(2) {
            return "No compatible playback callbacks arrived. Check macOS system-audio permission."
        }
        if !hasSignal && startedAt.duration(to: now) > .seconds(5) {
            return "No app audio reached the tap. Play sound in the app and check macOS system-audio permission."
        }
        return nil
    }

    private func check(_ status: OSStatus, _ operation: String) throws {
        if status != noErr { throw HALError(operation: operation, status: status) }
    }

    // No locks, allocations, dispatch, or logging inside the realtime callback.
    static func renderStereo(inputs: UnsafeMutableAudioBufferListPointer, outputs: UnsafeMutableAudioBufferListPointer,
                             gain: Float, signal: inout Bool) -> Bool {
        guard let source = stereo(inputs), let destination = stereo(outputs),
              source.frames == destination.frames, source.frames > 0 else { return false }

        for frame in 0..<source.frames {
            let left = source.left[frame * source.stride]
            let right = source.right[frame * source.stride]
            signal = signal || abs(left) > 0.00001 || abs(right) > 0.00001
            destination.left[frame * destination.stride] = left.isFinite ? left * gain : 0
            destination.right[frame * destination.stride] = right.isFinite ? right * gain : 0
        }
        return true
    }

    private typealias Stereo = (left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>, stride: Int, frames: Int)

    private static func stereo(_ buffers: UnsafeMutableAudioBufferListPointer) -> Stereo? {
        switch buffers.count {
        case 1:
            let buffer = buffers[0]
            guard buffer.mNumberChannels == 2, let data = buffer.mData,
                  buffer.mDataByteSize % 8 == 0, buffer.mDataByteSize > 0 else { return nil }
            let samples = data.assumingMemoryBound(to: Float.self)
            return (samples, samples.advanced(by: 1), 2, Int(buffer.mDataByteSize) / 8)
        case 2:
            let a = buffers[0], b = buffers[1]
            guard a.mNumberChannels == 1, b.mNumberChannels == 1,
                  a.mDataByteSize == b.mDataByteSize, a.mDataByteSize % 4 == 0, a.mDataByteSize > 0,
                  let left = a.mData, let right = b.mData else { return nil }
            return (left.assumingMemoryBound(to: Float.self), right.assumingMemoryBound(to: Float.self), 1, Int(a.mDataByteSize) / 4)
        default:
            return nil
        }
    }

    static func sampleCheck() -> Bool {
        var source: [Float] = [0.5, -0.5, 1, -1]
        var destination: [Float] = .init(repeating: 0, count: 4)
        var signal = false
        let result = source.withUnsafeMutableBytes { source in
            destination.withUnsafeMutableBytes { destination in
                var input = AudioBufferList(mNumberBuffers: 1, mBuffers: AudioBuffer(mNumberChannels: 2, mDataByteSize: 16, mData: source.baseAddress))
                var output = AudioBufferList(mNumberBuffers: 1, mBuffers: AudioBuffer(mNumberChannels: 2, mDataByteSize: 16, mData: destination.baseAddress))
                return withUnsafeMutablePointer(to: &input) { input in
                    withUnsafeMutablePointer(to: &output) { output in
                        renderStereo(inputs: UnsafeMutableAudioBufferListPointer(input), outputs: UnsafeMutableAudioBufferListPointer(output), gain: 0.25, signal: &signal)
                    }
                }
            }
        }
        return result && signal && destination == [0.125, -0.125, 0.25, -0.25]
    }
}

private struct RouteError: LocalizedError {
    let text: String
    init(_ text: String) { self.text = text }
    var errorDescription: String? { text }
}
