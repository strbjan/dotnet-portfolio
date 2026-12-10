using System.Text.Json;
using Linienlage.Core;

public sealed class RoutePreferences(string file,Network network)
{
    private readonly object gate=new();
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public SavedRoute[] Read()
    {
        lock(gate)
        {
            if(!File.Exists(file))return [];
            return JsonSerializer.Deserialize<SavedRoute[]>(File.ReadAllText(file),Json)??[];
        }
    }

    public bool Save(SavedRoute[] routes)
    {
        if(routes.Length>12||routes.Any(x=> x is null||x.From==x.To||!network.Lines.Any(l=>l.Id==x.Line&&l.Stops.Contains(x.From)&&l.Stops.Contains(x.To))))return false;
        lock(gate)
        {
            var staging=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllBytes(staging,JsonSerializer.SerializeToUtf8Bytes(routes.Distinct(),Json));
                File.Move(staging,file,true);
            }
            finally{if(File.Exists(staging))File.Delete(staging);}
            return true;
        }
    }
}
