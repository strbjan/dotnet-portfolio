import Foundation

@main
struct ScannerSmoke {
    static func main() throws {
        let fm = FileManager.default
        let root = fm.temporaryDirectory.appendingPathComponent("freesize-smoke-\(UUID().uuidString)", isDirectory: true)
        let archive = root.appendingPathComponent("archive", isDirectory: true)
        let docs = root.appendingPathComponent("docs", isDirectory: true)
        try fm.createDirectory(at: archive, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: root) }
        try fm.createDirectory(at: docs, withIntermediateDirectories: true)
        try Data(repeating: 1, count: 2_048).write(to: archive.appendingPathComponent("large.bin"))
        try Data(repeating: 2, count: 10).write(to: docs.appendingPathComponent("notes.txt"))
        try Data(repeating: 3, count: 5).write(to: root.appendingPathComponent("small.txt"))
        try fm.createSymbolicLink(at: archive.appendingPathComponent("loop"), withDestinationURL: root)

        let report = try DiskScanner.scan(root)
        precondition(report.root.bytes == 2_063)
        precondition(report.root.fileCount == 3 && report.root.folderCount == 2)
        precondition(report.linksSkipped == 1 && report.unavailableSkipped == 0 && !report.reachedLimit)
        precondition(report.root.children.map(\.name) == ["archive", "docs"])
        precondition(report.root.largestFiles.map(\.name) == ["large.bin", "notes.txt", "small.txt"])
        precondition(report.root.cleanupCandidate?.name == "archive")
        precondition(report.root.children.first?.largestFiles.map(\.name) == ["large.bin"])
        print("FreeSize scanner smoke test passed")
    }
}
