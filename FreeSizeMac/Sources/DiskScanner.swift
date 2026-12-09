import Foundation

struct ScanFile: Identifiable, Sendable {
    let url: URL
    let bytes: Int64
    var id: URL { url }
    var name: String { url.lastPathComponent }
}

struct FolderNode: Identifiable, Sendable {
    let url: URL
    let bytes: Int64
    let fileCount: Int
    let folderCount: Int
    let children: [FolderNode]
    let largestFiles: [ScanFile]
    var id: URL { url }
    var name: String { url.lastPathComponent.isEmpty ? url.path : url.lastPathComponent }

    var cleanupCandidate: FolderNode? {
        guard bytes > 0, let largest = children.first, Double(largest.bytes) / Double(bytes) >= 0.25
        else { return nil }
        return largest
    }
}

struct ScanReport: Sendable {
    let root: FolderNode
    let linksSkipped: Int
    let unavailableSkipped: Int
    let reachedLimit: Bool
}

enum DiskScanner {
    private static let keys: Set<URLResourceKey> = [
        .isDirectoryKey, .isSymbolicLinkKey, .isRegularFileKey, .fileSizeKey
    ]
    private static let topCount = 15
    private static let maxEntries = 250_000
    private static let maxDepth = 64

    static func scan(_ url: URL) throws -> ScanReport {
        try Task.checkCancellation()
        let root = url.standardizedFileURL
        let info = try root.resourceValues(forKeys: keys)
        guard info.isDirectory == true, info.isSymbolicLink != true
        else { throw ScanError.invalidFolder }

        var state = State()
        let node = try walk(root, depth: 0, state: &state)
        return ScanReport(root: node, linksSkipped: state.links,
                          unavailableSkipped: state.errors, reachedLimit: state.limited)
    }

    private struct State {
        var entries = 0
        var links = 0
        var errors = 0
        var limited = false
    }

    private static func walk(_ url: URL, depth: Int, state: inout State) throws -> FolderNode {
        try Task.checkCancellation()
        var bytes: Int64 = 0
        var fileCount = 0
        var folderCount = 0
        var children: [FolderNode] = []
        var files: [ScanFile] = []

        // One-level enumerator is lazy, so even very wide folders respect the entry ceiling.
        var enumerationError: Error?
        guard let entries = FileManager.default.enumerator(
            at: url, includingPropertiesForKeys: Array(keys),
            options: [.skipsSubdirectoryDescendants],
            errorHandler: { _, error in enumerationError = error; return false }
        ) else { throw ScanError.invalidFolder }

        while let child = entries.nextObject() as? URL {
            try Task.checkCancellation()
            guard state.entries < maxEntries else { state.limited = true; break }
            state.entries += 1
            do {
                let info = try child.resourceValues(forKeys: keys)
                if info.isSymbolicLink == true {
                    state.links += 1
                } else if info.isDirectory == true {
                    guard depth < maxDepth else { state.limited = true; continue }
                    let node = try walk(child, depth: depth + 1, state: &state)
                    children.append(node)
                    bytes = sum(bytes, node.bytes)
                    fileCount += node.fileCount
                    folderCount += 1 + node.folderCount
                    for file in node.largestFiles { insert(file, in: &files) }
                } else if info.isRegularFile == true, let size = info.fileSize, size >= 0 {
                    let file = ScanFile(url: child, bytes: Int64(size))
                    bytes = sum(bytes, file.bytes)
                    fileCount += 1
                    insert(file, in: &files)
                }
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                state.errors += 1
            }
        }

        if let enumerationError {
            if depth == 0 { throw enumerationError }
            state.errors += 1
        }
        try Task.checkCancellation()

        children.sort {
            $0.bytes != $1.bytes ? $0.bytes > $1.bytes : $0.url.path < $1.url.path
        }
        return FolderNode(url: url, bytes: bytes, fileCount: fileCount,
                          folderCount: folderCount, children: children, largestFiles: files)
    }

    private static func insert(_ file: ScanFile, in list: inout [ScanFile]) {
        if let index = list.firstIndex(where: {
            $0.bytes != file.bytes ? $0.bytes < file.bytes : $0.url.path > file.url.path
        }) {
            list.insert(file, at: index)
        } else if list.count < topCount {
            list.append(file)
        }
        if list.count > topCount { list.removeLast() }
    }

    private static func sum(_ lhs: Int64, _ rhs: Int64) -> Int64 {
        let (value, overflow) = lhs.addingReportingOverflow(rhs)
        return overflow ? .max : value
    }

    private enum ScanError: LocalizedError {
        case invalidFolder
        var errorDescription: String? { "Choose an accessible folder rather than a file or symbolic link." }
    }
}
