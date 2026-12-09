using System.Text.Json;

sealed class BoardStore
{
    private readonly object gate = new();
    private readonly string path;
    private List<Job> rows;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public BoardStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "board.json");
        // Do not silently overwrite an unreadable board.
        rows = File.Exists(path) ? JsonSerializer.Deserialize<List<Job>>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("board.json has no board.") : [];
    }

    public Job[] Read()
    {
        lock (gate) return rows.OrderByDescending(row => row.UpdatedAt).ToArray();
    }

    public bool Change(Func<List<Job>, bool> update)
    {
        lock (gate)
        {
            var next = new List<Job>(rows);
            if (!update(next)) return false;
            WriteAtomically(path, JsonSerializer.Serialize(next, Json));
            rows = next;
            return true;
        }
    }

    internal static void WriteAtomically(string path, string data)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream)) writer.Write(data);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
