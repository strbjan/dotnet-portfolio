using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Linienlage.Core;

public sealed record JourneyLeg(string Line,string Direction,string From,string To,DateTime Departure,DateTime Arrival,
    DateTime? ScheduledDeparture,bool Walk,double[][] Points);
public sealed record Journey(JourneyLeg[] Legs)
{
    public DateTime Departure=>Legs[0].Departure;
    public DateTime Arrival=>Legs[^1].Arrival;
    public int Transfers=>Math.Max(0,Legs.Count(x=>!x.Walk)-1);
}

public static class JourneyReader
{
    public static Journey[] Read(string payload,int start,int finish,DateTime nowVienna)
    {
        if(payload.Length>600_000)throw new XmlException("Journey response is too large.");
        using var reader=XmlReader.Create(new StringReader(payload),new XmlReaderSettings
            {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=600_000});
        var list=XDocument.Load(reader).Root;
        if(list?.Name!="itdRouteList")throw new XmlException("Unexpected journey response.");
        var routes=new List<Journey>();
        foreach(var route in list.Elements("itdRoute").Take(4))
        {
            var legs=new List<JourneyLeg>();
            var parts=route.Element("itdPartialRouteList")?.Elements("itdPartialRoute").Take(20).ToArray()??[];
            if(parts.Length==0)continue;
            var endpoints=parts.SelectMany(x=>x.Elements("itdPoint")).ToArray();
            if(endpoints.FirstOrDefault(x=>Attr(x,"usage")=="departure")?.Attribute("stopID")?.Value!=start.ToString(CultureInfo.InvariantCulture)||
               endpoints.LastOrDefault(x=>Attr(x,"usage")=="arrival")?.Attribute("stopID")?.Value!=finish.ToString(CultureInfo.InvariantCulture))continue;
            foreach(var part in parts)
            {
                var a=part.Elements("itdPoint").FirstOrDefault(x=>Attr(x,"usage")=="departure");
                var b=part.Elements("itdPoint").LastOrDefault(x=>Attr(x,"usage")=="arrival");
                if(a is null||b is null||ReadTime(a.Element("itdDateTime")) is not { } dep||
                   ReadTime(b.Element("itdDateTime")) is not { } arr||arr<dep){legs.Clear();break;}
                var means=part.Element("itdMeansOfTransport");
                var walk=Attr(part,"type")!="PT";
                var line=walk?"Fußweg":Attr(means,"shortname");
                if(line.Length==0)line=Attr(means,"name");
                if(!walk&&line.Length==0){legs.Clear();break;}
                var path=part.Element("itdPathCoordinates");
                double[][] points=[];
                if(path?.Element("coordEllipsoid")?.Value=="WGS84"&&path.Element("coordType")?.Value=="GEO_DECIMAL")
                {
                    points=path.Descendants("itdCoordinateBaseElem").Take(2000)
                        .Select(el=>Point(el.Element("x")?.Value,el.Element("y")?.Value))
                        .OfType<double[]>().ToArray();
                }
                var from=Attr(a,"nameWO"); if(from.Length==0)from=Attr(a,"name");
                var to=Attr(b,"nameWO"); if(to.Length==0)to=Attr(b,"name");
                legs.Add(new(line,Attr(means,"destination"),from,to,dep,arr,ReadTime(a.Element("itdDateTimeTarget")),walk,points));
            }
            if(legs.Count>0&&legs[0].Departure>=nowVienna.AddMinutes(-1)&&legs[^1].Arrival>=legs[0].Departure)
                routes.Add(new(legs.ToArray()));
        }
        return routes.GroupBy(x=>(x.Departure,x.Arrival,string.Join("/",x.Legs.Select(l=>l.Line))))
            .Select(g=>g.First()).OrderBy(x=>x.Arrival).ThenBy(x=>x.Departure).Take(3).ToArray();
    }

    private static double[]? Point(string? x,string? y)
    {
        if(!double.TryParse(x,NumberStyles.Float,CultureInfo.InvariantCulture,out var lon)||
           !double.TryParse(y,NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||
           !(lon is >=16.05 and <=16.76&&lat is >=47.95 and <=48.45))return null;
        return [42+(lon-16.24)*2720,44+(48.32-lat)*4150];
    }
    private static DateTime? ReadTime(XElement? node)
    {
        var date=node?.Element("itdDate"); var time=node?.Element("itdTime");
        if(!int.TryParse(Attr(date,"year"),out var y)||!int.TryParse(Attr(date,"month"),out var m)||
           !int.TryParse(Attr(date,"day"),out var d)||!int.TryParse(Attr(time,"hour"),out var h)||
           !int.TryParse(Attr(time,"minute"),out var min))return null;
        try{return new DateTime(y,m,d,h,min,0);}catch(ArgumentOutOfRangeException){return null;}
    }
    private static string Attr(XElement? node,string key)
    {
        var value=node?.Attribute(key)?.Value??"";
        return value.Length>130?value[..130]:value;
    }
}
