import AppKit
import SwiftUI

@main @MainActor
struct FreeSizeApp: App {
    @StateObject private var model = ScanModel()

    var body: some Scene {
        WindowGroup("FreeSize") {
            ContentView(model: model)
                .frame(minWidth: 760, minHeight: 470)
        }
        .defaultSize(width: 940, height: 640)
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("Choose Folder…", action: model.choose)
                    .keyboardShortcut("o")
            }
        }
    }
}

@MainActor
final class ScanModel: ObservableObject {
    @Published private(set) var report: ScanReport?
    @Published private(set) var trail: [FolderNode] = []
    @Published private(set) var status: String?
    @Published private(set) var scanning = false
    private var scanTask: Task<Void, Never>?
    private var scanID: UUID?

    var current: FolderNode? { trail.last }

    func choose() {
        let picker = NSOpenPanel()
        picker.canChooseDirectories = true
        picker.canChooseFiles = false
        picker.allowsMultipleSelection = false
        picker.canCreateDirectories = false
        picker.resolvesAliases = true
        picker.prompt = "Scan"
        picker.message = "FreeSize reads sizes and names only. It never deletes or changes your files."
        picker.begin { response in
            guard response == .OK, let url = picker.url else { return }
            Task { @MainActor in self.start(url) }
        }
    }

    func start(_ url: URL) {
        scanTask?.cancel()
        let id = UUID()
        scanID = id
        scanning = true
        status = "Scanning \(url.lastPathComponent.isEmpty ? url.path : url.lastPathComponent)…"

        scanTask = Task { [weak self] in
            let worker = Task.detached(priority: .userInitiated) {
                try DiskScanner.scan(url)
            }
            do {
                let result = try await withTaskCancellationHandler {
                    try await worker.value
                } onCancel: {
                    worker.cancel()
                }
                guard let self, self.scanID == id, !Task.isCancelled else { return }
                self.report = result
                self.trail = [result.root]
                self.status = nil
            } catch {
                guard let self, self.scanID == id, !Task.isCancelled else { return }
                self.status = "Could not scan this folder: \(error.localizedDescription)"
            }
            guard let self, self.scanID == id else { return }
            self.scanning = false
            self.scanID = nil
            self.scanTask = nil
        }
    }

    func cancel() {
        scanID = nil
        scanTask?.cancel()
        scanTask = nil
        scanning = false
        status = "Scan cancelled."
    }

    func enter(_ node: FolderNode) { trail.append(node) }

    func navigate(to index: Int) {
        guard trail.indices.contains(index) else { return }
        trail = Array(trail.prefix(index + 1))
    }
}

struct ContentView: View {
    @ObservedObject var model: ScanModel

    var body: some View {
        Group {
            if let node = model.current {
                HSplitView {
                    folderList(node)
                        .frame(minWidth: 215, idealWidth: 255, maxWidth: 350)
                    details(node)
                        .frame(minWidth: 460)
                }
            } else {
                VStack(spacing: 14) {
                    Image(systemName: "internaldrive")
                        .font(.system(size: 46, weight: .light))
                        .foregroundStyle(Color.accentColor)
                        .accessibilityHidden(true)
                    Text("See what takes up space").font(.title2.bold())
                    Text("Choose a folder to find its largest files and subfolders.")
                        .foregroundStyle(.secondary)
                    Button("Choose Folder…", action: model.choose)
                        .buttonStyle(.borderedProminent)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(Color(nsColor: .textBackgroundColor))
            }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            Divider()
            HStack(spacing: 8) {
                if model.scanning {
                    ProgressView().controlSize(.small)
                    Text(model.status ?? "Scanning…")
                    Spacer()
                    Button("Cancel", action: model.cancel)
                } else {
                    Image(systemName: "lock")
                    Text(model.status ?? "Read only · No files are modified")
                    Spacer()
                }
            }
            .font(.callout)
            .foregroundStyle(.secondary)
            .padding(.horizontal, 16)
            .padding(.vertical, 8)
            .background(.bar)
        }
        .toolbar {
            Button(action: model.choose) {
                Label("Choose Folder", systemImage: "folder.badge.plus")
            }
        }
    }

    private func folderList(_ node: FolderNode) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Button {
                model.navigate(to: model.trail.count - 2)
            } label: {
                Label("Parent folder", systemImage: "chevron.left")
            }
            .disabled(model.trail.count < 2)
            .padding(12)

            List {
                Section("Subfolders · largest first") {
                    if node.children.isEmpty {
                        Text("No scanned subfolders").foregroundStyle(.secondary)
                    }
                    ForEach(node.children) { child in
                        Button {
                            model.enter(child)
                        } label: {
                            HStack {
                                Image(systemName: "folder").foregroundStyle(Color.accentColor)
                                Text(child.name).lineLimit(1)
                                Spacer(minLength: 4)
                                Text(byteString(child.bytes))
                                    .font(.caption.monospacedDigit())
                                    .foregroundStyle(.secondary)
                                Image(systemName: "chevron.right")
                                    .font(.caption2.weight(.semibold))
                                    .foregroundStyle(.tertiary)
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .help(child.url.path)
                    }
                }
            }
            .listStyle(.sidebar)
        }
        .background(Color(nsColor: .controlBackgroundColor))
    }

    private func details(_ node: FolderNode) -> some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 5) {
                        ForEach(model.trail.indices, id: \.self) { index in
                            if index > 0 {
                                Image(systemName: "chevron.right")
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                            }
                            Button(model.trail[index].name) { model.navigate(to: index) }
                                .buttonStyle(.link)
                                .disabled(index == model.trail.count - 1)
                        }
                    }
                }
                VStack(alignment: .leading, spacing: 4) {
                    Text(node.name).font(.system(size: 30, weight: .semibold))
                    Text(node.url.path).font(.callout).foregroundStyle(.secondary).textSelection(.enabled)
                }

                HStack(spacing: 10) {
                    metric("Logical size", byteString(node.bytes), "internaldrive")
                    metric("Files", node.fileCount.formatted(), "doc")
                    metric("Subfolders", node.folderCount.formatted(), "folder")
                }

                if let candidate = node.cleanupCandidate {
                    VStack(alignment: .leading, spacing: 6) {
                        Label("Largest folder to review", systemImage: "sparkle.magnifyingglass")
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(Color.accentColor)
                        Button { model.enter(candidate) } label: {
                            Text(candidate.name).font(.headline)
                        }
                        .buttonStyle(.link)
                        Text("\(byteString(candidate.bytes)) · \(share(candidate.bytes, of: node.bytes)) of this folder")
                            .font(.callout)
                        Text("This folder accounts for at least 25% of the scan at this level. Size alone doesn’t make a folder safe to delete.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(13)
                    .background(Color.accentColor.opacity(0.10), in: RoundedRectangle(cornerRadius: 10))
                }

                if let report = model.report,
                   report.linksSkipped > 0 || report.unavailableSkipped > 0 || report.reachedLimit {
                    Label {
                        Text("\(report.linksSkipped) links and \(report.unavailableSkipped) unavailable entries skipped across the scan.\(report.reachedLimit ? " Scan limit reached; results are partial." : "")")
                            .font(.callout)
                    } icon: {
                        Image(systemName: "info.circle")
                    }
                    .foregroundStyle(.secondary)
                }

                chart(node)
                fileList(node)
                Text("Sizes are logical file lengths, not allocated disk blocks. Packages may appear as folders.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            .padding(22)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .background(Color(nsColor: .textBackgroundColor))
    }

    private func chart(_ node: FolderNode) -> some View {
        VStack(alignment: .leading, spacing: 9) {
            Text("Largest subfolders").font(.headline)
            if node.children.isEmpty {
                Text("No subfolders to rank.").foregroundStyle(.secondary)
            }
            ForEach(Array(node.children.prefix(12))) { child in
                Button {
                    model.enter(child)
                } label: {
                    VStack(alignment: .leading, spacing: 4) {
                        HStack {
                            Text(child.name).lineLimit(1)
                            Spacer()
                            Text("\(byteString(child.bytes)) · \(share(child.bytes, of: node.bytes))")
                                .font(.callout.monospacedDigit())
                                .foregroundStyle(.secondary)
                        }
                        ProgressView(value: Double(child.bytes), total: Double(max(node.bytes, 1)))
                            .progressViewStyle(.linear)
                            .accessibilityLabel("Folder share")
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Open \(child.name) in FreeSize")
            }
        }
    }

    private func fileList(_ node: FolderNode) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Largest individual files").font(.headline)
            if node.largestFiles.isEmpty {
                Text("No regular files found.").foregroundStyle(.secondary)
            }
            ForEach(node.largestFiles) { file in
                HStack(alignment: .center, spacing: 9) {
                    Image(systemName: "doc").foregroundStyle(.secondary)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(file.name).lineLimit(1)
                        let folder = file.url.deletingLastPathComponent()
                        if folder.path != node.url.path {
                            let relative = folder.pathComponents.dropFirst(node.url.pathComponents.count).joined(separator: "/")
                            Text(relative).font(.caption).foregroundStyle(.secondary).lineLimit(1)
                        }
                    }
                    Spacer()
                    Text(byteString(file.bytes)).font(.callout.monospacedDigit()).foregroundStyle(.secondary)
                    Button {
                        NSWorkspace.shared.activateFileViewerSelecting([file.url])
                    } label: {
                        Image(systemName: "arrow.up.forward.square")
                    }
                    .buttonStyle(.borderless)
                    .accessibilityLabel("Reveal \(file.name) in Finder")
                    .help("Reveal in Finder")
                }
                .help(file.url.path)
                Divider()
            }
        }
    }

    private func metric(_ name: String, _ value: String, _ icon: String) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            Label(name, systemImage: icon)
                .font(.caption.weight(.medium))
                .foregroundStyle(.secondary)
            Text(value)
                .font(.title3.monospacedDigit().weight(.semibold))
                .lineLimit(1)
                .minimumScaleFactor(0.65)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(12)
        .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 10))
    }

    private func byteString(_ bytes: Int64) -> String {
        ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }

    private func share(_ part: Int64, of whole: Int64) -> String {
        (whole == 0 ? 0 : Double(part) / Double(whole)).formatted(.percent.precision(.fractionLength(0)))
    }
}
