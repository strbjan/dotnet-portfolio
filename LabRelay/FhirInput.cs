using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LabRelay;

public record Measure(string Id, string Code, string Label, decimal Value, string Unit);
public record Report(string Key, string ReportId, string Subject, string Status, string Code, DateTimeOffset Issued, Measure[] Results);
public record Issue(string Code, string Path, string Detail);
public record ParseResult(Report? Report, Issue[] Issues);

public static partial class FhirInput
{
    public const string SystemId = "https://labrelay.example/report-id";
    public const string CodeSystem = "https://labrelay.example/codes";
    public const int Limit = 65_536;
    private static readonly JsonElement Empty = default;

    public static ParseResult Parse(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > Limit) return new(null, [new("payload-too-large", "$", "The demo accepts at most 64 KiB.")]);
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 28 });
            return Validate(doc.RootElement);
        }
        catch (JsonException)
        {
            return new(null, [new("malformed-json", "$", "Payload is not valid JSON.")]);
        }
    }

    private static ParseResult Validate(JsonElement root)
    {
        var issues = new List<Issue>();
        void Fail(string code, string path, string detail) => issues.Add(new(code, path, detail));
        if (Read(root,"resourceType") != "Bundle" || Read(root,"type") != "collection")
            return new(null, [new("bundle-required", "$", "Expected an R4 Bundle with type collection.")]);

        var entries = Array(root,"entry").Take(61).ToArray();
        if (entries.Length is < 2 or > 60)
            return new(null, [new("entry-count", "Bundle.entry", "Provide a report and observations (maximum 60 entries).")]);
        var resources = entries.Select(e => Prop(e,"resource")).ToArray();
        if (resources.Any(r => Read(r,"resourceType") is not ("DiagnosticReport" or "Observation")))
            return new(null, [new("resource-type", "Bundle.entry", "Only DiagnosticReport and Observation entries are supported in this demo.")]);

        var reports = resources.Where(r => Read(r,"resourceType") == "DiagnosticReport").ToArray();
        if (reports.Length != 1)
            return new(null, [new("report-count", "Bundle.entry", "Exactly one DiagnosticReport is required.")]);
        var report = reports[0];
        var id = Read(report,"id");
        var identifier = Array(report,"identifier").Where(i => Read(i,"system") == SystemId).ToArray();
        var key = identifier.Length == 1 ? Read(identifier[0],"value") : "";
        var subject = Read(Prop(report,"subject"),"reference");
        var status = Read(report,"status");
        var reportCode = Code(Prop(report,"code"));
        var issuedText = Read(report,"issued");
        var references = Array(report,"result").Select(r => Read(r,"reference")).ToArray();
        if (!IdPattern().IsMatch(id)) Fail("report-id","DiagnosticReport.id","Use a synthetic report ID beginning with demo-.");
        if (!IdPattern().IsMatch(key)) Fail("identifier","DiagnosticReport.identifier","Provide one LabRelay demo identifier.");
        if (!PatientPattern().IsMatch(subject)) Fail("synthetic-subject","DiagnosticReport.subject","Only Patient/demo-… references are permitted.");
        if (status is not ("final" or "corrected")) Fail("status","DiagnosticReport.status","This workflow handles final and corrected reports.");
        if (reportCode is null) Fail("report-code","DiagnosticReport.code","A synthetic report code is required.");
        if (!DatePattern().IsMatch(issuedText) || !DateTimeOffset.TryParse(issuedText,CultureInfo.InvariantCulture,DateTimeStyles.None,out _))
            Fail("issued","DiagnosticReport.issued","Use a complete ISO 8601 timestamp with timezone.");
        if (references.Length is < 1 or > 50 || references.Distinct(StringComparer.Ordinal).Count() != references.Length)
            Fail("result-list","DiagnosticReport.result","Provide 1 to 50 distinct Observation references.");

        var observationMap = new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach (var obs in resources.Where(r => Read(r,"resourceType") == "Observation"))
        {
            var obsId = Read(obs,"id");
            if (!IdPattern().IsMatch(obsId) || !observationMap.TryAdd("Observation/"+obsId,obs))
                Fail("observation-id","Bundle.entry[].resource.id","Observation IDs must be unique and synthetic.");
        }

        var results = new List<Measure>();
        foreach (var (reference,index) in references.Select((value,index) => (value,index)))
        {
            var path = $"DiagnosticReport.result[{index}]";
            if (!observationMap.TryGetValue(reference,out var obs))
            {
                Fail("missing-observation",path,"Referenced Observation is missing from this bundle.");
                continue;
            }

            var measureCode = Code(Prop(obs,"code"));
            var quantity = Prop(obs,"valueQuantity");
            var value = Prop(quantity,"value");
            var unit = Read(quantity,"unit");
            if (Read(Prop(obs,"subject"),"reference") != subject)
                Fail("subject-mismatch",path,"The Observation subject differs from the report subject.");
            if (Read(obs,"status") is not ("final" or "corrected"))
                Fail("observation-status",path,"Observation must be final or corrected.");
            if (measureCode is null || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var numeric) || unit != "demo units")
            {
                Fail("observation-value",path,"Expected a demo code, decimal quantity, and demo units.");
                continue;
            }
            // Display names are derived from known synthetic codes, never copied from submitted free text.
            results.Add(new(Read(obs,"id"),measureCode,measureCode switch
            {
                "demo-analyte-a" => "Demo analyte A",
                "demo-analyte-b" => "Demo analyte B",
                _ => "Synthetic measurement"
            },numeric,unit));
        }
        if (observationMap.Keys.Except(references,StringComparer.Ordinal).Any())
            Fail("unreferenced-observation","Bundle.entry","Each submitted Observation must be referenced by the report.");

        if (issues.Count > 0) return new(null,issues.ToArray());
        var issued = DateTimeOffset.Parse(issuedText,CultureInfo.InvariantCulture).ToUniversalTime();
        return new(new(key,id,subject,status,reportCode!,issued,results.OrderBy(x => x.Id,StringComparer.Ordinal).ToArray()),[]);
    }

    private static JsonElement Prop(JsonElement value,string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key,out var v) ? v : Empty;
    private static string Read(JsonElement value,string key) =>
        Prop(value,key) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";
    private static IEnumerable<JsonElement> Array(JsonElement value,string key) =>
        Prop(value,key) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
    private static string? Code(JsonElement element) => Array(element,"coding")
        .Where(c => Read(c,"system") == CodeSystem)
        .Select(c => Read(c,"code"))
        .FirstOrDefault(c => IdPattern().IsMatch(c));
    [GeneratedRegex(@"\Ademo-[a-z0-9][a-z0-9-]{0,35}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
    [GeneratedRegex(@"\APatient/demo-[a-z0-9][a-z0-9-]{0,35}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PatientPattern();
    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
}
