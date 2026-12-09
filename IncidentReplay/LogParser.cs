using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

record ImportSource(string Name, string Format, string Text);
record LogEntry(DateTimeOffset Timestamp, string Source, int Line, string Level, string Message, string? TraceId, string Raw);
record ParseIssue(int Line, string Reason);
record ParseResult(string Source, LogEntry[] Entries, int Rejected, ParseIssue[] Issues);

static partial class LogParser
{
    [GeneratedRegex(@"^(?<time>[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2}))\s+\[?(?<level>[A-Za-z]+)\]?\s+(?<message>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TextLine();
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoWithOffset();
    [GeneratedRegex(@"(?:^|\s)(?:trace_id|traceId|correlation_id|correlationId|trace)=([A-Za-z0-9_.-]{1,128})(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Trace();

    public static ParseResult Parse(ImportSource source)
    {
        var entries = new List<LogEntry>();
        var issues = new List<ParseIssue>();
        var rejected = 0;
        var lineNumber = 0;
        var name = source.Name.Trim();
        using var reader = new StringReader(source.Text);
        while (reader.ReadLine() is { } raw)
        {
            lineNumber++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (line.Length > 8_000) throw new FormatException("Zeile zu lang (max. 8.000 Zeichen).");
                if (entries.Count >= 3_000) throw new FormatException("Importlimit von 3.000 Ereignissen pro Quelle.");
                var json = source.Format == "jsonl" || (source.Format == "auto" && line.StartsWith('{'));
                var (timestamp, level, message, trace) = json ? ReadJson(line) : ReadText(line);
                if (!IsoWithOffset().IsMatch(timestamp) ||
                    !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
                    throw new FormatException("ISO-8601-Zeitstempel mit Offset oder Z erwartet.");
                if (string.IsNullOrWhiteSpace(message)) throw new FormatException("Meldung fehlt.");
                entries.Add(new(instant.ToUniversalTime(), name, lineNumber, Normalize(level), message, trace, raw));
            }
            catch (FormatException error)
            {
                rejected++;
                if (issues.Count < 20) issues.Add(new(lineNumber, error.Message));
            }
            catch (JsonException)
            {
                rejected++;
                if (issues.Count < 20) issues.Add(new(lineNumber, "Ungültiges JSON."));
            }
        }
        return new(name, entries.ToArray(), rejected, issues.ToArray());
    }

    private static (string, string, string, string?) ReadJson(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("JSON-Objekt pro Zeile erwartet.");
        string? Value(params string[] keys)
        {
            foreach (var key in keys)
                if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(v.GetString()))
                    return v.GetString()!.Trim();
            return null;
        }
        return (Value("timestamp", "time", "@timestamp") ?? "", Value("level", "severity") ?? "UNKNOWN",
            Value("message", "msg") ?? "", Value("traceId", "trace_id", "correlationId", "correlation_id"));
    }

    private static (string, string, string, string?) ReadText(string line)
    {
        var match = TextLine().Match(line);
        if (!match.Success) throw new FormatException("Format: ZEITSTEMPEL LEVEL Meldung.");
        var message = match.Groups["message"].Value;
        var trace = Trace().Match(message);
        return (match.Groups["time"].Value, match.Groups["level"].Value, message,
            trace.Success ? trace.Groups[1].Value : null);
    }

    private static string Normalize(string level) => level.ToUpperInvariant() switch
    {
        "DEBUG" or "TRACE" => "DEBUG",
        "INFO" or "INFORMATION" => "INFO",
        "WARN" or "WARNING" => "WARN",
        "ERROR" or "ERR" => "ERROR",
        "CRITICAL" or "FATAL" => "ERROR",
        _ => "UNKNOWN"
    };
}
