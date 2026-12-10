using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

record FitProfile(string Skills = "", string Locations = "");
record FitInput(string? Text);
sealed class FitProblem(string message) : Exception(message);

sealed class InstantFit(string directory)
{
    const int TextLimit = 20000, PageLimit = 1500000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string file = Path.Combine(directory, "instant-profile.json");
    private readonly object gate = new();
    private static readonly HttpClient Http = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        MaxResponseHeadersLength = 32, MaxConnectionsPerServer = 2,
        ConnectTimeout = TimeSpan.FromSeconds(4)
    });
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly (string Name, string Pattern)[] SkillPatterns = [
        ("C#", @"(?<![\w#])c#"), (".NET", @"\b(?:asp\.net|\.net\b|dotnet\b)|(?<!\w)\.net\b"),
        ("SQL", @"\b(?:sql|sql server|mssql|postgresql|t-sql)\b"),
        ("Entity Framework", @"\b(?:entity framework|ef core)\b"), ("Testing", @"\b(?:tests?|testing|unit[- ]?tests?|qualitätssicherung|xunit)\b"),
        ("Git", @"\bgit\b"), ("KI-Coding", @"\b(?:ki[- ](?:coding|gestützt)|coding mit ki|ki[- ]?tools|ai coding|copilot|ki[- ]agents?)\b"),
        ("JavaScript", @"\bjavascript\b"), ("TypeScript", @"\btype\s*script\b"), ("Angular", @"\bangular\b"),
        ("React", @"\breact\b"), ("Java", @"\bjava\b"), ("Python", @"\bpython\b"), ("PowerShell", @"\bpowershell\b"),
        ("Windows", @"\bwindows\b"), ("Active Directory", @"\bactive directory\b"), ("Linux", @"\blinux\b"), ("VMware", @"\bvmware\b"),
        ("Netzwerke", @"\b(?:netzwerk\w*|networking)\b"), ("IT-Support", @"\b(?:it[- ]support|\d(?:nd|rd)[- ]level|helpdesk)\b"),
        ("Elektronik", @"\b(?:elektronik|elektrotechnik|electronic\w*)\b"),
        ("Führerschein B", @"\b(?:führerschein(?:\s+der)?(?:\s+klasse)?\s+b|führerschein b)\b"),
        ("Scrum", @"\bscrum\b"), ("Azure", @"\bazure\b"), ("Docker", @"\bdocker\b"), ("REST", @"\brest(?:ful)?\b"),
        ("WPF", @"\bwpf\b"), ("WinForms", @"\bwinforms\b"), ("CI/CD", @"\bci/cd\b"), ("SAP", @"\bsap\b")
    ];

    public FitProfile Profile()
    {
        lock (gate) {
            var info = new FileInfo(file);
            return info.Exists && info.LinkTarget is null && info.Length < 10000
                ? JsonSerializer.Deserialize<FitProfile>(File.ReadAllText(file), Json) ?? new()
                : new();
        }
    }

    public FitProfile Save(FitProfile input)
    {
        if (input.Skills is null || input.Locations is null ||
            input.Skills.Length > 1200 || input.Locations.Length > 500) throw new FitProblem("Profil ist zu lang.");
        var safe = new FitProfile(input.Skills.Trim(), input.Locations.Trim());
        lock (gate) BoardStore.WriteAtomically(file, JsonSerializer.Serialize(safe, Json));
        return safe;
    }

    internal static Uri? Target(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || u.Scheme != "https" ||
            u.UserInfo.Length != 0 || !u.IsDefaultPort) return null;
        return u.Host switch {
            "www.karriere.at" or "karriere.at" when Match(u.AbsolutePath, @"^/jobs/[0-9]{5,12}/?$")
                => new("https://www.karriere.at" + u.AbsolutePath.TrimEnd('/')),
            "devjobs.at" or "en.devjobs.at" or "www.devjobs.at" => DevJobs(u),
            _ => null
        };
    }

    private static Uri? DevJobs(Uri uri)
    {
        var path = Regex.Match(uri.AbsolutePath, @"^/job/([a-f0-9]{32})/?$", RegexOptions.IgnoreCase, RegexTimeout);
        if (!path.Success && Match(uri.AbsolutePath, @"^/jobs(?:/[\w-]+)?/?$"))
            path = Regex.Match(uri.Query, @"(?:[?&])job=([a-f0-9]{32})(?:&|$)", RegexOptions.IgnoreCase, RegexTimeout);
        return path.Success ? new("https://devjobs.at/job/" + path.Groups[1].Value.ToLowerInvariant()) : null;
    }

    public async Task<ListingAssessment> Analyze(Job job, FitInput input, CancellationToken token)
    {
        var profile = Profile();
        var profileTerms = SkillPatterns.Where(x => Match(profile.Skills, x.Pattern)).Select(x => x.Name).ToHashSet();
        if (profileTerms.Count == 0) throw new FitProblem("Bitte zuerst dein Profil für den Abgleich speichern (z. B. C#, .NET, SQL).");
        var supplied = input.Text?.Trim() ?? "";
        if (supplied.Length > TextLimit) throw new FitProblem("Bitte höchstens 20.000 Zeichen Inseratstext einfügen.");
        var pasted = supplied.Length > 0;
        var listing = pasted ? (supplied, "") : await ReadPosting(job.Url, token);
        var body = listing.Item1;
        if (body.Length < 100) throw new FitProblem("Zu wenig Inseratstext für eine Bewertung. Bitte die Aufgaben und Anforderungen einfügen.");
        var lines = SplitLines(body).ToArray();
        // Prefer the actual qualification section; do not score generic role text if it exists.
        var start = Array.FindIndex(lines, x => Match(x, @"^(ihr profil|dein profil|was du mitbringst|das bringst du mit|anforderungen|qualifikationen|qualifications|requirements|erfahrung(?: und ausbildung)?)\b"));
        var relevant = start < 0 ? lines : lines.Skip(start + 1)
            .TakeWhile(x => !Match(x, @"^(wir bieten|das bieten wir|unser angebot|benefits|was dich erwartet|gehalt|our offer)\b")).ToArray();
        if (relevant.Length == 0) relevant = lines;
        var evidence = string.Join('\n', relevant);
        var needed = SkillPatterns.Where(x => Match(evidence, x.Pattern)).Select(x => x.Name).ToArray();
        if (needed.Length == 0) throw new FitProblem("Keine eindeutig erkennbaren Profilanforderungen im Text. Bitte den Abschnitt „Anforderungen“ einfügen.");
        var matches = needed.Where(profileTerms.Contains).ToArray();
        var unknown = needed.Where(x => !profileTerms.Contains(x)).ToArray();
        string location = string.IsNullOrWhiteSpace(listing.Item2) ? job.Location : listing.Item2;
        var wants = profile.Locations.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool inArea = wants.Any(place => location.Contains(place, StringComparison.OrdinalIgnoreCase));
        bool remote = Match(body, @"\b(?:100\s*%\s*remote|vollständig remote|fully remote|full remote)\b") &&
            !Match(body, @"\b(?:kein(?:e|en)?|nicht|no|not|ohne)\s+(?:100\s*%\s*)?(?:vollständig\s+|fully\s+)?remote\b");
        bool homeOffice = Match(body, @"\b(?:home\s*office|hybrid|telearbeit|remote)\b");
        int score = Math.Clamp(1 + (int)Math.Round(4.0 * matches.Length / needed.Length, MidpointRounding.AwayFromZero), 1, 5);
        var gaps = unknown.Take(4).Select(x => x + ": im Profil nicht belegt.").ToList();
        if (wants.Length > 0 && location.Length > 0 && !inArea && !remote) {
            score = Math.Min(3, score);
            gaps.Insert(0, "Standort außerhalb der gespeicherten Wunschorte; Remote-Anteil klären.");
        }
        if (location.Length == 0) gaps.Insert(0, "Arbeitsort nicht eindeutig belegt.");
        var requirements = relevant.Where(x => x.Length is >= 18 and <= 200 &&
            (start >= 0 || SkillPatterns.Any(a => Match(x, a.Pattern))))
            .Distinct().Take(5).Select(x => Cap(x, 180)).ToArray();
        if (requirements.Length == 0) requirements = needed.Take(5).ToArray();
        var strengths = matches.Take(6).Select(x => x + ": in Profil und Inserat genannt.").ToArray();
        var summary = "Quelle: " + (pasted ? "eingefügter Inseratstext." : "öffentliches Inserat.") +
            (location.Length > 0 ? " Ort: " + Cap(location, 120) + "." : "") +
            (homeOffice ? " Homeoffice/Remote erwähnt; Umfang im Inserat prüfen." : "");
        var reason = $"Lokaler Abgleich: {matches.Length} von {needed.Length} erkannten Fachbegriffen passen zum Profil." +
            (wants.Length > 0 && location.Length > 0 && !inArea && !remote ? " Der Standort drückt die Bewertung." : "") +
            " Das ist keine Einladungsprognose.";
        return new(summary, requirements, score, reason, strengths, gaps.Take(5).ToArray(), "instant");
    }

    private static bool Match(string s, string p) => Regex.IsMatch(s, p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
    private static string Cap(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;
    private static IEnumerable<string> SplitLines(string s) => s.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Trim(' ', '•', '-', '\t')).Where(x => x.Length > 0);

    private static bool JobSchema(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("@type", out var t)) return false;
        return t.ValueKind == JsonValueKind.String ? t.GetString() == "JobPosting" :
            t.ValueKind == JsonValueKind.Array && t.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "JobPosting");
    }
    private static IEnumerable<JsonElement> Entries(JsonElement ele)
    {
        if (ele.ValueKind == JsonValueKind.Array) {
            foreach (var item in ele.EnumerateArray()) foreach (var child in Entries(item)) yield return child;
        } else if (ele.ValueKind == JsonValueKind.Object) {
            if (JobSchema(ele)) yield return ele;
            if (ele.TryGetProperty("@graph", out var graph) && graph.ValueKind == JsonValueKind.Array)
                foreach (var child in Entries(graph)) yield return child;
        }
    }

    internal static (string Text, string Location) Extract(string page)
    {
        foreach (Match script in Regex.Matches(page,
            """<script\b[^>]*type\s*=\s*["']application/ld\+json["'][^>]*>(?<data>.*?)</script\s*>""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout))
        {
            try {
                using var document = JsonDocument.Parse(script.Groups["data"].Value, new JsonDocumentOptions { MaxDepth = 28 });
                foreach (var entry in Entries(document.RootElement))
                {
                    if (!entry.TryGetProperty("description", out var desc) || desc.ValueKind != JsonValueKind.String) continue;
                    var text = WebUtility.HtmlDecode(desc.GetString() ?? "");
                    text = Regex.Replace(text, @"</(?:p|li|h[1-6]|div|ul)>|<br\s*/?>", "\n", RegexOptions.IgnoreCase, RegexTimeout);
                    text = Regex.Replace(text, @"<[^>]{1,2048}>", " ", RegexOptions.None, RegexTimeout);
                    var qualification = entry.TryGetProperty("qualifications", out var qual) && qual.ValueKind == JsonValueKind.String ? qual.GetString()?.Trim() : null;
                    if (!string.IsNullOrWhiteSpace(qualification) && !text.Contains(qualification, StringComparison.OrdinalIgnoreCase))
                        text += "\nAnforderungen\n" + Regex.Replace(WebUtility.HtmlDecode(qualification), @"<[^>]{1,2048}>", "\n", RegexOptions.None, RegexTimeout);
                    var location = "";
                    if (entry.TryGetProperty("jobLocation", out var loc)) {
                        if (loc.ValueKind == JsonValueKind.Array) loc = loc.EnumerateArray().FirstOrDefault();
                        if (loc.ValueKind == JsonValueKind.Object && loc.TryGetProperty("address", out var addr) && addr.ValueKind == JsonValueKind.Object
                            && addr.TryGetProperty("addressLocality", out var place) && place.ValueKind == JsonValueKind.String) location = place.GetString() ?? "";
                    }
                    if (text.Trim().Length >= 100) return (Cap(text.Trim(), TextLimit), Cap(location, 120));
                }
            } catch (JsonException) { }
        }
        throw new FitProblem("Keine lesbare Stellenbeschreibung gefunden. Bitte den Inseratstext einfügen.");
    }

    private static async Task<(string, string)> ReadPosting(string raw, CancellationToken token)
    {
        var target = Target(raw) ?? throw new FitProblem("Link-Abruf ist für Einzelinserate auf DEVjobs.at und karriere.at verfügbar. Für andere Seiten bitte den Inseratstext einfügen.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(7));
        try {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > PageLimit ||
                response.Content.Headers.ContentType?.MediaType != "text/html")
                throw new FitProblem("Inserat konnte nicht direkt gelesen werden. Bitte den Inseratstext einfügen.");
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            int len;
            while ((len = await stream.ReadAsync(buffer, limit.Token)) > 0) {
                if (ms.Length + len > PageLimit) throw new FitProblem("Das Inserat ist zum Abrufen zu groß. Bitte den Text einfügen.");
                ms.Write(buffer, 0, len);
            }
            return Extract(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or RegexMatchTimeoutException) {
            throw new FitProblem("Inserat konnte nicht direkt gelesen werden. Bitte den Inseratstext einfügen.");
        }
    }
}
