import AppKit
import CoreAudio
import Foundation

struct OutputDevice: Identifiable, Equatable {
    let id: AudioObjectID
    let name: String
}

struct AudioApplication: Identifiable {
    let id: AudioObjectID
    let pid: pid_t
    let name: String
    let icon: NSImage?
}

struct OutputLevel {
    let volume: Double?
    let canSetVolume: Bool
    let mute: Bool?
    let canSetMute: Bool
    static let unknown = OutputLevel(volume: nil, canSetVolume: false, mute: nil, canSetMute: false)
}

struct HALError: LocalizedError {
    let operation: String
    let status: OSStatus
    var errorDescription: String? { "\(operation) (Core Audio: \(status))." }
}

enum CoreAudioState {
    static let system = AudioObjectID(kAudioObjectSystemObject)
    static let global = kAudioObjectPropertyScopeGlobal
    static let output = kAudioDevicePropertyScopeOutput

    static func property(_ selector: AudioObjectPropertySelector,
                         _ scope: AudioObjectPropertyScope = global,
                         _ element: AudioObjectPropertyElement = kAudioObjectPropertyElementMain) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: element)
    }

    static func get<T>(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress, initial: T) -> T? {
        var address = address
        var value = initial
        var size = UInt32(MemoryLayout<T>.size)
        let status = withUnsafeMutablePointer(to: &value) { pointer in
            AudioObjectGetPropertyData(object, &address, 0, nil, &size, UnsafeMutableRawPointer(pointer))
        }
        return status == noErr && size == MemoryLayout<T>.size ? value : nil
    }

    static func ids(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) throws -> [AudioObjectID] {
        var address = address
        var size: UInt32 = 0
        let status = AudioObjectGetPropertyDataSize(object, &address, 0, nil, &size)
        guard status == noErr else { throw HALError(operation: "Could not read the audio inventory", status: status) }
        guard size > 0 else { return [] }
        let stride = MemoryLayout<AudioObjectID>.stride
        var values = [AudioObjectID](repeating: 0, count: (Int(size) + stride - 1) / stride)
        let read = values.withUnsafeMutableBytes { AudioObjectGetPropertyData(object, &address, 0, nil, &size, $0.baseAddress!) }
        guard read == noErr else { throw HALError(operation: "The audio inventory changed; try again", status: read) }
        return Array(values.prefix(Int(size) / stride))
    }

    static func settable(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> Bool {
        var address = address
        var writable = DarwinBoolean(false)
        return AudioObjectHasProperty(object, &address) &&
            AudioObjectIsPropertySettable(object, &address, &writable) == noErr && writable.boolValue
    }

    static func set<T>(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress, _ newValue: T) throws {
        var address = address
        var value = newValue
        let status = withUnsafePointer(to: &value) {
            AudioObjectSetPropertyData(object, &address, 0, nil, UInt32(MemoryLayout<T>.size), UnsafeRawPointer($0))
        }
        guard status == noErr else { throw HALError(operation: "Could not update the audio setting", status: status) }
    }

    static func string(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        guard let value = get(object, property(selector), initial: Optional<Unmanaged<CFString>>.none),
              let value else { return nil }
        return value.takeRetainedValue() as String
    }

    static func outputs() throws -> [OutputDevice] {
        try ids(system, property(kAudioHardwarePropertyDevices)).compactMap { id in
            guard let streams = try? ids(id, property(kAudioDevicePropertyStreams, output)), !streams.isEmpty else { return nil }
            let hidden = get(id, property(kAudioDevicePropertyIsHidden), initial: UInt32(0)) ?? 0
            guard hidden == 0 else { return nil }
            return OutputDevice(id: id, name: string(id, kAudioObjectPropertyName) ?? "Audio Device \(id)")
        }.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    static var defaultOutput: AudioObjectID? {
        guard let id = get(system, property(kAudioHardwarePropertyDefaultOutputDevice), initial: AudioObjectID(0)), id != 0
        else { return nil }
        return id
    }

    static func selectOutput(_ id: AudioObjectID) throws {
        try set(system, property(kAudioHardwarePropertyDefaultOutputDevice), id)
    }

    @MainActor static func applications() throws -> [AudioApplication] {
        let processes = try ids(system, property(kAudioHardwarePropertyProcessObjectList))
        return processes.compactMap { id in
            guard get(id, property(kAudioProcessPropertyIsRunningOutput), initial: UInt32(0)) == 1,
                  let pid = get(id, property(kAudioProcessPropertyPID), initial: pid_t(0)),
                  pid > 0, pid != ProcessInfo.processInfo.processIdentifier,
                  let app = NSRunningApplication(processIdentifier: pid), app.activationPolicy == .regular,
                  let name = app.localizedName else { return nil }
            return AudioApplication(id: id, pid: pid, name: name, icon: app.icon)
        }.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    private static func channels(_ id: AudioObjectID) -> Int {
        var address = property(kAudioDevicePropertyStreamConfiguration, output)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(id, &address, 0, nil, &size) == noErr,
              size >= MemoryLayout<AudioBufferList>.size else { return 0 }
        let raw = UnsafeMutableRawPointer.allocate(byteCount: Int(size), alignment: MemoryLayout<AudioBufferList>.alignment)
        defer { raw.deallocate() }
        guard AudioObjectGetPropertyData(id, &address, 0, nil, &size, raw) == noErr else { return 0 }
        let list = UnsafeMutableAudioBufferListPointer(raw.assumingMemoryBound(to: AudioBufferList.self))
        return list.reduce(0) { $0 + Int($1.mNumberChannels) }
    }

    private static func controls<T>(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector, _ initial: T)
    -> [(address: AudioObjectPropertyAddress, value: T, writable: Bool)] {
        let main = property(selector, output)
        if let value = get(id, main, initial: initial) {
            return [(main, value, settable(id, main))]
        }
        let count = channels(id)
        guard count > 0 else { return [] }
        return (1...count).compactMap { index in
            let channel = property(selector, output, AudioObjectPropertyElement(index))
            guard let value = get(id, channel, initial: initial) else { return nil }
            return (channel, value, settable(id, channel))
        }
    }

    static func level(_ id: AudioObjectID) -> OutputLevel {
        let volumes = controls(id, kAudioDevicePropertyVolumeScalar, Float32(0))
        let mutes = controls(id, kAudioDevicePropertyMute, UInt32(0))
        let volume: Double? = volumes.isEmpty ? nil : Double(volumes.map(\.value).reduce(0, +)) / Double(volumes.count)
        return OutputLevel(volume: volume, canSetVolume: !volumes.isEmpty && volumes.allSatisfy(\.writable),
                           mute: mutes.isEmpty ? nil : mutes.allSatisfy { $0.value != 0 },
                           canSetMute: !mutes.isEmpty && mutes.allSatisfy(\.writable))
    }

    private static func update<T>(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector, _ value: T) throws {
        let properties = controls(id, selector, value)
        guard !properties.isEmpty && properties.allSatisfy(\.writable) else {
            throw HALError(operation: "This output has no writable hardware control", status: kAudioHardwareUnsupportedOperationError)
        }
        var written = 0
        do {
            for property in properties {
                try set(id, property.address, value)
                written += 1
            }
        } catch {
            // Best-effort rollback if disconnected during a multi-channel update.
            for property in properties.prefix(written) { try? set(id, property.address, property.value) }
            throw error
        }
    }

    static func setVolume(_ id: AudioObjectID, _ volume: Double) throws {
        try update(id, kAudioDevicePropertyVolumeScalar, Float32(max(0, min(1, volume))))
    }

    static func setMute(_ id: AudioObjectID, _ mute: Bool) throws {
        try update(id, kAudioDevicePropertyMute, UInt32(mute ? 1 : 0))
    }
}
