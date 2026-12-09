import AppKit
import CoreAudio
import SwiftUI

@MainActor
final class MixerModel: ObservableObject {
    @Published private(set) var devices: [OutputDevice] = []
    @Published private(set) var selected: AudioObjectID?
    @Published private(set) var level = OutputLevel.unknown
    @Published private(set) var applications: [AudioApplication] = []
    @Published private(set) var inventoryError: String?
    @Published var operationError: String?
    @Published var proposedRoute: AudioApplication?
    @Published private(set) var routedApp: AudioApplication?
    @Published private(set) var appGain = 1.0
    @Published private(set) var routeConfirmed = false
    @Published private(set) var routeNotice: String?
    var draggingVolume = false
    private var route: LiveAppRoute?
    private var refreshTimer: Timer?
    private var terminationObserver: NSObjectProtocol?
    private var tick = 0

    init() {
        let timer = Timer(timeInterval: 0.4, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.backgroundTick() }
        }
        // Keep the route watchdog alive independently of the menu-bar popup.
        RunLoop.main.add(timer, forMode: .common)
        refreshTimer = timer
        terminationObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.willTerminateNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.stopRoute() }
        }
        refresh()
    }

    deinit {
        refreshTimer?.invalidate()
        if let terminationObserver { NotificationCenter.default.removeObserver(terminationObserver) }
    }

    private func backgroundTick() {
        if tick == 0 { refresh() }
        watchRoute()
        tick = (tick + 1) % 5
    }

    func quit() {
        stopRoute()
        NSApplication.shared.terminate(nil)
    }

    func refresh() {
        var errors: [String] = []
        do { devices = try CoreAudioState.outputs() }
        catch { errors.append(error.localizedDescription) }
        let current = CoreAudioState.defaultOutput
        if !draggingVolume || selected != current { level = current.map(CoreAudioState.level) ?? .unknown }
        selected = current
        do { applications = try CoreAudioState.applications() }
        catch {
            applications = []
            errors.append(error.localizedDescription)
        }
        inventoryError = errors.isEmpty ? nil : errors.joined(separator: " ")
    }

    func choose(_ id: AudioObjectID?) {
        guard let id, id != selected else { return }
        stopRoute()
        perform { try CoreAudioState.selectOutput(id) }
    }

    func setVolume(_ value: Double) {
        guard let selected, level.canSetVolume else { return }
        // Do not write to a stale device if the default changed externally.
        guard CoreAudioState.defaultOutput == selected else { refresh(); return }
        perform(reload: false) {
            try CoreAudioState.setVolume(selected, value)
            level = CoreAudioState.level(selected)
        }
    }

    func toggleMute() {
        guard let selected, let current = level.mute, level.canSetMute else { return }
        guard CoreAudioState.defaultOutput == selected else { refresh(); return }
        perform { try CoreAudioState.setMute(selected, !current) }
    }

    func startRoute(for app: AudioApplication) {
        proposedRoute = nil
        guard route == nil, let output = CoreAudioState.defaultOutput else { return }
        guard CoreAudioState.get(app.id, CoreAudioState.property(kAudioProcessPropertyPID), initial: pid_t(0)) == app.pid else {
            routeNotice = "That app is no longer available."
            return
        }
        do {
            route = try LiveAppRoute(processID: app.id, outputID: output)
            appGain = 1
            routeConfirmed = false
            routedApp = app
            routeNotice = nil
        } catch {
            routeNotice = error.localizedDescription
        }
    }

    func setAppGain(_ value: Double) {
        guard let route, routeConfirmed else { return }
        appGain = value
        route.setGain(value)
    }

    func stopRoute(reason: String? = nil) {
        route?.stop()
        route = nil
        routedApp = nil
        routeConfirmed = false
        appGain = 1
        routeNotice = reason
    }

    func watchRoute() {
        guard let route, let app = routedApp else { return }
        if CoreAudioState.defaultOutput != route.outputID {
            stopRoute(reason: "The default output changed. The app is no longer routed.")
        } else if CoreAudioState.get(route.processID, CoreAudioState.property(kAudioProcessPropertyPID), initial: pid_t(0)) != app.pid {
            stopRoute(reason: "The audio app closed or restarted. The route was stopped.")
        } else if let failure = route.failure() {
            stopRoute(reason: failure)
        } else if route.hasSignal && !routeConfirmed {
            routeConfirmed = true
        }
    }

    private func perform(reload: Bool = true, _ operation: () throws -> Void) {
        do { try operation(); operationError = nil }
        catch { operationError = error.localizedDescription }
        if reload { refresh() }
    }
}

struct MixerView: View {
    @ObservedObject var model: MixerModel

    var body: some View {
        VStack(spacing: 0) {
            header
            ScrollViewReader { reader in
                ScrollView {
                    VStack(alignment: .leading, spacing: 15) {
                        deviceSection
                        if model.proposedRoute != nil || model.routedApp != nil || model.routeNotice != nil {
                            routeSection.id("route-controls")
                            activitySection
                        } else {
                            activitySection
                            routeSection.id("route-controls")
                        }
                    }
                    .padding(16)
                }
                .onChange(of: model.proposedRoute?.id) { _, selected in
                    guard selected != nil else { return }
                    DispatchQueue.main.async {
                        withAnimation { reader.scrollTo("route-controls", anchor: .top) }
                    }
                }
            }
            Divider()
            HStack {
                Spacer()
                Button("Quit Audio Mixer") { model.quit() }
                    .buttonStyle(.glass)
                    .controlSize(.small)
                    .keyboardShortcut("q", modifiers: .command)
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 9)
        }
        .frame(width: 385, height: 465)
        .background(.background)
        .onAppear { model.refresh() }
        .onDisappear {
            // Discard confirmation only. An already authorized route stays active.
            model.proposedRoute = nil
            model.draggingVolume = false
        }
    }

    private var header: some View {
        HStack(spacing: 14) {
            Image(systemName: "slider.horizontal.3")
                .font(.system(size: 24, weight: .semibold))
                .foregroundStyle(.tint)
                .frame(width: 50, height: 50)
                .glassEffect(.regular, in: .rect(cornerRadius: 16))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 4) {
                Text("Audio Mixer").font(.title2.weight(.semibold))
                Text("Playback and output on this Mac").font(.subheadline).foregroundStyle(.secondary)
            }
            Spacer()
            Button {
                model.operationError = nil
                model.refresh()
            } label: {
                Label("Refresh", systemImage: "arrow.clockwise")
                    .labelStyle(.iconOnly)
            }
            .buttonStyle(.glass)
            .help("Refresh playback and device state")
            .keyboardShortcut("r", modifiers: .command)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 13)
        .background(.bar)
    }

    private var deviceSection: some View {
        VStack(alignment: .leading, spacing: 13) {
            Label("Output", systemImage: "speaker.wave.2")
                .font(.headline)
            if model.devices.isEmpty {
                Text("No playback devices available.").foregroundStyle(.secondary)
            } else {
                Picker("Playback device", selection: Binding(get: { model.selected }, set: model.choose)) {
                    if !model.devices.contains(where: { $0.id == model.selected }) {
                        Text("No selectable default").tag(model.selected)
                    }
                    ForEach(model.devices) { device in
                        Text(device.name).tag(Optional(device.id))
                    }
                }
                .labelsHidden()
                .accessibilityLabel("Playback device")
            }
            if let volume = model.level.volume {
                HStack(spacing: 12) {
                    Image(systemName: "speaker.wave.1").foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Slider(value: Binding(get: { model.level.volume ?? volume }, set: model.setVolume), in: 0...1,
                           onEditingChanged: { active in
                        model.draggingVolume = active
                        if !active { model.refresh() }
                    })
                    .disabled(!model.level.canSetVolume)
                    .accessibilityLabel("Output volume")
                    .accessibilityValue("\(Int((volume * 100).rounded())) percent")
                    Text("\(Int((volume * 100).rounded()))%")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(minWidth: 43, alignment: .trailing)
                }
            } else if model.selected != nil {
                Text("This device does not report a hardware volume control.")
                    .font(.subheadline).foregroundStyle(.secondary)
            }
            if let muted = model.level.mute {
                Button(action: model.toggleMute) {
                    Label(muted ? "Unmute output" : "Mute output",
                          systemImage: muted ? "speaker.slash.fill" : "speaker.slash")
                }
                .buttonStyle(.glass)
                .disabled(!model.level.canSetMute)
            }
            if let error = model.operationError ?? model.inventoryError {
                Label(error, systemImage: "exclamationmark.triangle")
                    .font(.footnote).foregroundStyle(.orange)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(13)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 18))
    }

    private var activitySection: some View {
        VStack(alignment: .leading, spacing: 9) {
            Label("Active audio apps", systemImage: "waveform")
                .font(.headline)
            if model.applications.isEmpty {
                Text("Play sound in an app to see it here.")
                    .font(.subheadline).foregroundStyle(.secondary)
                    .padding(.vertical, 10)
            } else {
                ForEach(model.applications) { app in
                    HStack(spacing: 11) {
                        if let icon = app.icon {
                            Image(nsImage: icon).resizable().frame(width: 30, height: 30)
                                .accessibilityHidden(true)
                        }
                        Text(app.name).lineLimit(1)
                        Spacer()
                        if app.id == model.routedApp?.id {
                            Label("Routed", systemImage: "waveform")
                                .font(.caption).foregroundStyle(.secondary)
                        } else {
                            Button("Mix app") { model.proposedRoute = app }
                                .buttonStyle(.glass)
                                .controlSize(.small)
                                .disabled(model.routedApp != nil || model.selected == nil)
                                .accessibilityLabel("Mix \(app.name)")
                        }
                    }
                    .padding(.horizontal, 13)
                    .padding(.vertical, 7)
                    .background(.quaternary.opacity(0.35), in: RoundedRectangle(cornerRadius: 10))
                }
            }
        }
    }
    private var routeSection: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label("App volume · Experimental", systemImage: "slider.horizontal.3")
                .font(.headline)
            if let app = model.routedApp {
                HStack {
                    Text(app.name).fontWeight(.medium)
                    Spacer()
                    Button("Stop routing") { model.stopRoute() }.buttonStyle(.glass)
                }
                if model.routeConfirmed {
                    HStack {
                        Slider(value: Binding(get: { model.appGain }, set: model.setAppGain), in: 0...1)
                            .accessibilityLabel("\(app.name) volume")
                        Text("\(Int((model.appGain * 100).rounded()))%")
                            .monospacedDigit().foregroundStyle(.secondary)
                    }
                } else {
                    Label("Waiting for audio from this app…", systemImage: "hourglass")
                        .foregroundStyle(.secondary)
                }
            } else if let app = model.proposedRoute {
                Text("Temporarily route \(app.name) through the current output. macOS may ask for system-audio permission. No audio is saved.")
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                HStack(spacing: 8) {
                    Button("Start live route") { model.startRoute(for: app) }
                        .buttonStyle(.glassProminent)
                    Button("Cancel") { model.proposedRoute = nil }
                        .buttonStyle(.glass)
                }
                .controlSize(.small)
            } else {
                Text("Choose Mix app beside a playing app. One app at a time; stereo devices only.")
                    .foregroundStyle(.secondary)
            }
            if let notice = model.routeNotice {
                Label(notice, systemImage: "info.circle").foregroundStyle(.secondary)
            }
        }
        .font(.subheadline)
        .padding(13)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 18))
    }
}

struct MixerApp: App {
    @StateObject private var model = MixerModel()

    var body: some Scene {
        MenuBarExtra {
            MixerView(model: model)
        } label: {
            Label("Audio Mixer", systemImage: model.routedApp == nil ? "speaker.wave.2" : "slider.horizontal.3")
        }
        .menuBarExtraStyle(.window)
    }
}
