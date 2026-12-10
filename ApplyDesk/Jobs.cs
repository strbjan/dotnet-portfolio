using System.Globalization;
using System.Text;

record JobInput(string? Company, string? Title, string? Location, string? Status, string? Url,
    int? Salary, DateOnly? FollowUp, string? Notes);
record StatusChange(string? From, string To, DateTimeOffset At);
record ListingAssessment(string? Summary, string[]? Requirements, int? FitStars, string? FitReason,
    string[]? Strengths, string[]? Gaps, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Source = null);
record Job(Guid Id, string Company, string Title, string Location, string Status, string Url,
    int? Salary, DateOnly? FollowUp, string Notes, StatusChange[] History, DateTimeOffset UpdatedAt, string? ImportSource = null, DateTimeOffset? DiscoveredAt = null, ListingAssessment? Assessment = null);

static class Rules
{
    public static readonly string[] Stages = ["saved", "applied", "interview", "offer", "closed"];
    public static Dictionary<string, string[]>? Validate(JobInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(input.Company) || input.Company.Length > 120)
            errors["company"] = ["Firma: 1–120 Zeichen."];
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 120)
            errors["title"] = ["Position: 1–120 Zeichen."];
        if (input.Location?.Length > 120) errors["location"] = ["Ort: maximal 120 Zeichen."];
        if (input.Notes?.Length > 4000) errors["notes"] = ["Notizen: maximal 4.000 Zeichen."];
        if (!Stages.Contains(input.Status)) errors["status"] = ["Unbekannter Status."];
        if (input.Salary is < 0 or > 10000000) errors["salary"] = ["Jahresbrutto liegt außerhalb des erlaubten Bereichs."];
        if (!string.IsNullOrWhiteSpace(input.Url) &&
            (input.Url.Length > 2048 || !Uri.TryCreate(input.Url.Trim(), UriKind.Absolute, out var url)
             || (url.Scheme != "https" && url.Scheme != "http") || string.IsNullOrEmpty(url.Host)))
            errors["url"] = ["Nur vollständige HTTP- oder HTTPS-Links sind erlaubt."];
        return errors.Count == 0 ? null : errors;
    }

    public static Job Make(JobInput input, Guid id, StatusChange[] history, DateTimeOffset updated) =>
        new(id, input.Company!.Trim(), input.Title!.Trim(), input.Location?.Trim() ?? "",
            input.Status!, input.Url?.Trim() ?? "", input.Salary, input.FollowUp,
            input.Notes?.Trim() ?? "", history, updated);

    public static bool CanMarkApplied(Job job) => job.Status == "saved" &&
        job.History.All(change => change.To == "saved");

    public static Job AsApplied(Job job, DateTimeOffset eventAt, DateTimeOffset updatedAt) =>
        job with { Status = "applied", History = [.. job.History, new("saved", "applied", eventAt)],
            UpdatedAt = updatedAt };

    public static Job[] Demo(DateOnly today)
    {
        JobInput[] sample = [
            new("Alpenbyte Labs", "Junior .NET Developer", "Wien · Hybrid", "saved", null, 48000, today.AddDays(3), "Im Gespräch nach Teamgröße und Code Reviews fragen."),
            new("Nordlicht Systeme", "IT Field Service Engineer", "Mödling", "saved", null, 46000, null, "Reisetätigkeit und Dienstauto abklären."),
            new("Donau Digital", "Application Support Engineer", "St. Pölten", "applied", null, 44500, today.AddDays(-2), "Nach dem Stand der Bewerbung fragen."),
            new("Signalwerk Solutions", "QA Engineer", "Wien", "applied", null, null, today, "Vorbereitung: API-Tests und Bug Reports."),
            new("Kiesel Cloud", "Technical Consultant", "Wien · Hybrid", "interview", null, 52500, today.AddDays(5), "Zwei Beispiele aus dem Support vorbereiten."),
            new("Bergstrom Office", "IT Service Technician", "Baden", "offer", null, 47000, today.AddDays(7), "Arbeitszeiten und Einarbeitung besprechen."),
            new("Mondpfad Software", "Junior Backend Developer", "Remote", "closed", null, 43500, null, "Prozess abgeschlossen.")
        ];
        var now = DateTimeOffset.UtcNow;
        return sample.Select((row, i) =>
        {
            var at = now.AddMinutes(-i);
            StatusChange[] history = row.Status == "saved" ? [new(null, "saved", at)] :
                [new(null, "saved", at.AddDays(-10)), new("saved", row.Status!, at)];
            return Make(row, Guid.NewGuid(), history, at);
        }).ToArray();
    }

    public static string Csv(IEnumerable<Job> jobs)
    {
        static string Escape(string value)
        {
            // Prevent spreadsheet formula evaluation in exported free-text cells.
            if (value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' ||
                value.FirstOrDefault() is '\t' or '\r' or '\n') value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        var result = new StringBuilder("Firma;Position;Ort;Status;Jahresbrutto_EUR;Wiedervorlage;Link;Notizen\r\n");
        foreach (var job in jobs)
        {
            string[] cells = [job.Company, job.Title, job.Location, job.Status,
                job.Salary?.ToString(CultureInfo.InvariantCulture) ?? "",
                job.FollowUp?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", job.Url, job.Notes];
            result.AppendJoin(';', cells.Select(Escape)).Append("\r\n");
        }
        return result.ToString();
    }
}
