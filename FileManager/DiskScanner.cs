namespace FileManager;

public sealed record DiskEntry(string Name, long Bytes);
public sealed record DiskReport(
    string Root, long TotalBytes, int FileCount, int FolderCount,
    int LinksSkipped, int ErrorsSkipped, bool Limited,
    IReadOnlyList<DiskEntry> Folders, IReadOnlyList<DiskEntry> LargestFiles);

public static class DiskScanner
{
    private const int MaxEntries = 250_000;
    private const int MaxDepth = 64;
    private const int TopCount = 15;

    private static readonly EnumerationOptions Enumerate = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false
    };

    public static DiskReport Scan(string path, CancellationToken cancellationToken)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var rootAttributes = File.GetAttributes(path);
        if (!rootAttributes.HasFlag(FileAttributes.Directory))
            throw new ArgumentException("Enter a folder path, not a file.");
        if (rootAttributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ArgumentException("Select the actual folder instead of a symbolic link or junction.");

        var root = new DirectoryInfo(path);
        var state = new ScanState();
        var total = Walk(root, 0, root, state, cancellationToken);
        var folders = state.Folders.OrderByDescending(x => x.Bytes)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var files = new List<DiskEntry>(TopCount);
        while (state.Files.TryDequeue(out var entry, out _))
        {
            files.Add(entry);
        }

        return new DiskReport(path, total, state.FileCount, state.FolderCount, state.Links,
            state.Errors, state.Limited, folders, files.OrderByDescending(x => x.Bytes)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static long Walk(DirectoryInfo folder, int depth, DirectoryInfo root, ScanState state,
        CancellationToken cancellationToken)
    {
        long bytes = 0;
        try
        {
            foreach (var item in folder.EnumerateFileSystemInfos("*", Enumerate))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.Entries >= MaxEntries)
                {
                    state.Limited = true;
                    break;
                }

                state.Entries++;
                try
                {
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        state.Links++;
                        continue;
                    }

                    if (item is DirectoryInfo child)
                    {
                        if (depth >= MaxDepth)
                        {
                            state.Limited = true;
                            continue;
                        }
                        state.FolderCount++;
                        var size = Walk(child, depth + 1, root, state, cancellationToken);
                        bytes += size;
                        if (depth == 0) state.Folders.Add(new DiskEntry(item.Name, size));
                    }
                    else if (item is FileInfo file)
                    {
                        var length = file.Length;
                        bytes += length;
                        state.FileCount++;
                        state.Files.Enqueue(new DiskEntry(Path.GetRelativePath(root.FullName, file.FullName), length), length);
                        if (state.Files.Count > TopCount) state.Files.Dequeue();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    state.Errors++;
                }
            }
        }
        catch (Exception ex) when (depth != 0 && ex is (IOException or UnauthorizedAccessException))
        {
            state.Errors++;
        }

        return bytes;
    }

    private sealed class ScanState
    {
        public int Entries, FileCount, FolderCount, Links, Errors;
        public bool Limited;
        public List<DiskEntry> Folders { get; } = [];
        public PriorityQueue<DiskEntry, long> Files { get; } = new();
    }
}
