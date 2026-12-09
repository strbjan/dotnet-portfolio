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
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
                File.Move(temp, path, overwrite: true);
                rows = next;
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return true;
        }
    }
}
