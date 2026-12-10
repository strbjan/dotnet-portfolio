using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Linienlage.Core;

public sealed record SavedRoute(string Line,int From,int To);
public sealed record Station(int Id,string Name,double[] Point,string[] Lines);
public sealed record Route(string Id,string Color,double[][] Points,int[] Stops);
public sealed record Network(string Date,string Source,string Sha256,Route[] Lines,Station[] Stations);
public sealed record Alert(string Id,string Title,string Detail,string Category,string[] Lines,string? Station,
    DateTimeOffset? Starts,DateTimeOffset? Ends);
public sealed record Departure(string Line,string Direction,DateTimeOffset? Planned,DateTimeOffset? Realtime,bool Cancelled);
public sealed record Feed<T>(string Status,DateTimeOffset? FetchedAt,T[] Items,string? Note=null);

public static class WienerLinien
{
    public static Alert[] Alerts(string json,DateTimeOffset now)
    {
        using var root=JsonDocument.Parse(json);
        var data=ReadData(root.RootElement);
        var categories=Items(data,"trafficInfoCategories")
            .Where(x=>x.TryGetProperty("id",out var id)&&id.TryGetInt32(out _))
            .GroupBy(x=>x.GetProperty("id").GetInt32()).ToDictionary(x=>x.Key,x=>Get(x.First(),"name"));
        return RequiredItems(data,"trafficInfos").Select(x =>
        {
            var name=Get(x,"name");
            var cat=x.TryGetProperty("refTrafficInfoCategoryId",out var id)&&id.TryGetInt32(out var n)
                ? categories.GetValueOrDefault(n) : null;
            x.TryGetProperty("time",out var time);
            x.TryGetProperty("attributes",out var attributes);
            var station=Get(attributes,"station");
            var reason=Get(attributes,"reason");
            var detail=string.Join(" · ", new[]{Get(x,"description"),reason}.Where(t=>!string.IsNullOrWhiteSpace(t)));
            return new Alert(name,Get(x,"title"),detail,cat??"hinweis",
                Items(x,"relatedLines").Select(l=>l.ValueKind==JsonValueKind.String ? l.GetString() : "").OfType<string>()
                    .Where(l=>l.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                string.IsNullOrWhiteSpace(station)?null:station, ParseTime(Get(time,"start")),ParseTime(Get(time,"end")));
        }).Where(a=>!string.IsNullOrWhiteSpace(a.Id)&&!string.IsNullOrWhiteSpace(a.Title)&&(a.Ends is null||a.Ends>now))
            .DistinctBy(a=>a.Id).OrderBy(a=>a.Category=="aufzugsinfo").ThenBy(a=>a.Starts>now).ToArray();
    }

    public static Departure[] Departures(string json,DateTimeOffset now)
    {
        using var root=JsonDocument.Parse(json);
        var data=ReadData(root.RootElement);
        return (from stop in RequiredItems(data,"monitors")
            from line in Items(stop,"lines")
            let departures=Child(line,"departures")
            from row in Items(departures,"departure")
            let times=Child(row,"departureTime")
            let planned=ParseTime(Get(times,"timePlanned"))
            let actual=ParseTime(Get(times,"timeReal"))
            let name=Get(line,"name")
            let destination=Get(line,"towards")
            let cancelled=Flag(row,"cancelled")||Flag(Child(row,"vehicle"),"cancelled")
            where (actual??planned)>=now.AddMinutes(-1)&&!string.IsNullOrWhiteSpace(name)
            select new Departure(name,destination,planned,actual,cancelled))
            .Distinct().OrderBy(r=>r.Realtime??r.Planned).Take(20).ToArray();
    }

    public static DateTimeOffset? ParseTime(string value)
    {
        if(value.Length==0)return null;
        if(Regex.IsMatch(value,@"[+-][0-9]{4}$",RegexOptions.CultureInvariant))
            value=value.Insert(value.Length-2,":");
        return DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)?time:null;
    }

    private static JsonElement ReadData(JsonElement root)
    {
        if(root.TryGetProperty("message",out var msg)&&msg.TryGetProperty("messageCode",out var code)
           &&code.TryGetInt32(out var n)&&n!=1)
            throw new InvalidDataException($"Wiener Linien API meldet Code {n}.");
        if(!root.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException("Wiener Linien API lieferte keinen Datenbereich.");
        return data;
    }

    private static IEnumerable<JsonElement> RequiredItems(JsonElement x,string key) =>
        x.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Array ? v.EnumerateArray() :
        throw new InvalidDataException($"Wiener Linien API lieferte kein Array: {key}.");
    private static IEnumerable<JsonElement> Items(JsonElement x,string key) =>
        x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Array ? v.EnumerateArray() : [];
    private static string Get(JsonElement x,string key) =>
        x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String ? v.GetString()??"" : "";
    private static JsonElement Child(JsonElement x,string key) =>
        x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var v)?v:default;
    private static bool Flag(JsonElement x,string key) =>
        x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.True;
}

public static class Impact
{
    public static bool ReferencesLine(Alert alert,string line) => alert.Lines.Contains(line,StringComparer.OrdinalIgnoreCase);
    public static bool ReferencesStation(Alert alert,Station stop) =>
        string.Equals(alert.Station,stop.Name,StringComparison.OrdinalIgnoreCase) &&
        (alert.Lines.Length==0||alert.Lines.Intersect(stop.Lines,StringComparer.OrdinalIgnoreCase).Any());
    public static string Status(Alert alert,Station start,Station finish,string line)
    {
        if(ReferencesStation(alert,start)||ReferencesStation(alert,finish))return "Station gemeldet";
        return ReferencesLine(alert,line)?"Linie gemeldet · Abschnitt offen":"Kein Bezug gemeldet";
    }
}
