using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Linienlage.Core;

public sealed record JourneyPoint(string Type,string Value);
public sealed record JourneyChoice(string Label,string Kind,JourneyPoint Point);
public sealed record JourneyAddressResult(Journey[] Trips,JourneyChoice[] StartChoices,JourneyChoice[] EndChoices,
    bool MissingStart,bool MissingEnd);
public enum JourneyMode { Walk, Metro, Tram, Bus, Rail, Transit }
public sealed record JourneyWalkStep(string Name,string Action,int? Meters,int? FromIndex,int? ToIndex);
public sealed record JourneyLeg(string Line,string Direction,string From,string To,DateTime Departure,DateTime Arrival,
    DateTime? ScheduledDeparture,JourneyMode Mode,double[][] Points,double[]? StartPoint,double[]? EndPoint,int? Meters)
{
    public bool Walk=>Mode==JourneyMode.Walk;
    public JourneyWalkStep[] WalkSteps { get; init; }=[];
}
public sealed record Journey(JourneyLeg[] Legs)
{
    public DateTime Departure=>Legs[0].Departure;
    public DateTime Arrival=>Legs[^1].Arrival;
    public int Transfers=>Math.Max(0,Legs.Count(x=>!x.Walk)-1);
}

public static class JourneyReader
{
    public static Journey[] Read(string payload,int start,int finish,DateTime nowVienna)
        => ReadRoutes(ReadXml(payload),new("stopID",start.ToString(CultureInfo.InvariantCulture)),
            new("stopID",finish.ToString(CultureInfo.InvariantCulture)),nowVienna,false);

    public static JourneyAddressResult ReadAddress(string payload,JourneyPoint start,JourneyPoint finish,DateTime nowVienna)
    {
        var root=ReadXml(payload);
        if(root.Name!="journeyResponse")throw new XmlException("Unexpected journey response.");
        var a=Verify(root,"origin",start);
        var b=Verify(root,"destination",finish);
        if(!a.Accepted||!b.Accepted)return new([],a.Choices,b.Choices,!a.Accepted&&a.Choices.Length==0,!b.Accepted&&b.Choices.Length==0);
        return new(root.Element("itdRouteList") is { } list?ReadRoutes(list,start,finish,nowVienna,true):[],[],[],false,false);
    }

    private static XElement ReadXml(string payload)
    {
        if(payload.Length>600_000)throw new XmlException("Journey response is too large.");
        using var reader=XmlReader.Create(new StringReader(payload),new XmlReaderSettings
            {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=600_000});
        return XDocument.Load(reader).Root??throw new XmlException("Missing journey response.");
    }

    private static (bool Accepted, JourneyChoice[] Choices) Verify(XElement root,string usage,JourneyPoint input)
    {
        if(input.Type!="any")return (true,[]);
        var endpoint=root.Elements("endpoint").FirstOrDefault(n=>Attr(n,"usage")==usage);
        if(Attr(endpoint,"state") is not ("list" or "identified"))return (false,[]);
        var nodes=endpoint!.Elements("odvNameElem").Where(InVienna).Take(30).ToArray();
        var choices=new List<JourneyChoice>();
        foreach(var node in nodes)
        {
            if(Attr(node,"mapName")!="WGS84[DD.ddddd]"||!Coordinates(Attr(node,"x"),Attr(node,"y"),out var x,out var y))continue;
            var kind=Attr(node,"anyType") switch {"singlehouse"=>"Adresse","street"=>"Straße","stop"=>"Haltestelle","poi"=>"Ort",_=>""};
            if(kind.Length==0)continue;
            var name=Clean(node.Value);
            if(name.Length==0||name.Length>130)continue;
            var id=Attr(node,"id");
            var point=kind=="Haltestelle"&&id.Length==8&&id.All(char.IsAsciiDigit)?new JourneyPoint("verifiedStop",id)
                :new JourneyPoint("coord",$"{x.ToString("0.000000",CultureInfo.InvariantCulture)}:{y.ToString("0.000000",CultureInfo.InvariantCulture)}:WGS84");
            choices.Add(new(name,kind,point));
        }
        var unique=choices.DistinctBy(x=>(x.Label,x.Point)).Take(8).ToArray();
        // Auto-proceed only for a provider-identified exact name. A fuzzy hit can be
        // offered as a choice, but must never silently become the submitted address.
        if(Attr(endpoint,"state")=="identified"&&unique.Length==1&&Comparable(unique[0].Label)==Comparable(input.Value))
            return (true,[]);
        return (false,unique);
    }

    private static string Clean(string value)=>string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    private static string Comparable(string value)
        => System.Text.RegularExpressions.Regex.Replace(Clean(value).ToUpperInvariant(),
            @"^\s*(?:WIEN[,]?\s+|1[0-2]\d{2}\s+)|[, ]+(?:1[0-2]\d{2}\s+)?WIEN$","").Trim();
    private static bool InVienna(XElement el)=>Attr(el,"omc") is "49000001" or "49000000";

    private static Journey[] ReadRoutes(XElement list,JourneyPoint start,JourneyPoint finish,DateTime nowVienna,bool viennaOnly)
    {
        if(list.Name!="itdRouteList")throw new XmlException("Unexpected journey response.");
        var routes=new List<Journey>();
        // EFA can include several already-departed alternatives before the
        // upcoming ones. Filter the bounded provider batch before limiting the UI.
        foreach(var route in list.Elements("itdRoute").Take(12))
        {
            var legs=new List<JourneyLeg>();
            var parts=route.Element("itdPartialRouteList")?.Elements("itdPartialRoute").Take(20).ToArray()??[];
            if(parts.Length==0)continue;
            var endpoints=parts.SelectMany(x=>x.Elements("itdPoint")).ToArray();
            if(!Matches(endpoints.FirstOrDefault(x=>Attr(x,"usage")=="departure"),start)||
               !Matches(endpoints.LastOrDefault(x=>Attr(x,"usage")=="arrival"),finish))continue;
            if(viennaOnly&&(endpoints.Any(x=>!InVienna(x))||parts
               .SelectMany(x=>x.Elements("itdStopSeq").Elements("itdPoint")).Any(x=>!InVienna(x))))continue;
            foreach(var part in parts)
            {
                var a=part.Elements("itdPoint").FirstOrDefault(x=>Attr(x,"usage")=="departure");
                var b=part.Elements("itdPoint").LastOrDefault(x=>Attr(x,"usage")=="arrival");
                if(a is null||b is null||ReadTime(a.Element("itdDateTime")) is not { } dep||
                   ReadTime(b.Element("itdDateTime")) is not { } arr||arr<dep){legs.Clear();break;}
                var means=part.Element("itdMeansOfTransport");
                var mode=ReadMode(part,means);
                if(mode is null){legs.Clear();break;}
                var walk=mode==JourneyMode.Walk;
                var line=walk?"Zu Fuß":Attr(means,"shortname");
                if(line.Length==0)line=Attr(means,"name");
                if(!walk&&line.Length==0){legs.Clear();break;}
                var path=part.Element("itdPathCoordinates");
                double[][] points=[];
                if(path?.Element("coordEllipsoid")?.Value=="WGS84"&&path.Element("coordType")?.Value=="GEO_DECIMAL")
                {
                    var compact=path.Element("itdCoordinateString");
                    var pathPoints=compact is null
                        ? path.Descendants("itdCoordinateBaseElem").Take(2501)
                            .Select(el=>Point(el.Element("x")?.Value,el.Element("y")?.Value)).ToArray()
                        : CompactPoints(compact);
                    if(pathPoints.Length<=2500&&pathPoints.All(p=>p is not null))points=pathPoints.OfType<double[]>().ToArray();
                }
                var from=Attr(a,"nameWO"); if(from.Length==0)from=Attr(a,"name");
                var to=Attr(b,"nameWO"); if(to.Length==0)to=Attr(b,"name");
                var meters=int.TryParse(Attr(part,"distance"),out var n)&&n is >=0 and <=100000?n:(int?)null;
                legs.Add(new(line,Attr(means,"destination"),Clean(from),Clean(to),dep,arr,ReadTime(a.Element("itdDateTimeTarget")),
                    mode.Value,points,Point(Attr(a,"x"),Attr(a,"y")),Point(Attr(b,"x"),Attr(b,"y")),meters)
                    {WalkSteps=walk?ReadWalkSteps(part,points.Length):[]});
            }
            if(legs.Count>0&&legs[0].Departure>=nowVienna.AddMinutes(-1)&&
               legs.Skip(1).Select((leg,i)=>leg.Departure>=legs[i].Arrival).All(x=>x))
                routes.Add(new(legs.ToArray()));
        }
        return routes.GroupBy(x=>(x.Departure,x.Arrival,string.Join("/",x.Legs.Select(l=>l.Line))))
            .Select(g=>g.First()).OrderBy(x=>x.Arrival).ThenBy(x=>x.Departure).Take(3).ToArray();
    }

    private static JourneyWalkStep[] ReadWalkSteps(XElement part,int points)
    {
        var entries=part.Element("itdITPathDescription")?.Element("itdITPathDescriptionList")?.Elements("itdITPathDescriptionElem");
        if(entries is null)return [];
        var steps=new List<JourneyWalkStep>();
        foreach(var entry in entries.Take(80))
        {
            var name=Clean(entry.Element("streetname")?.Value??"");
            if(name.Length>100||name.Any(char.IsControl))continue;
            var move=entry.Element("turningManoeuvre")?.Value;
            var rawDirection=entry.Element("turnDirection")?.Value;
            var action=move switch
            {
                "TURN"=>rawDirection switch { "LEFT"=>"Links", "SLIGHT_LEFT"=>"Leicht links",
                    "RIGHT"=>"Rechts", "SLIGHT_RIGHT"=>"Leicht rechts", _=>"" },
                "KEEP" when rawDirection=="STRAIGHT"=>"Geradeaus",
                "ORIGIN"=>"Start",
                _=>""
            };
            if(name.Length==0&&action.Length==0)continue;
            int? d=int.TryParse(entry.Element("distance")?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out var m)&&m is >=0 and <=100000?m:null;
            int? a=null,b=null;
            if(int.TryParse(entry.Element("fromPathCoordIdx")?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out var from)&&
               int.TryParse(entry.Element("toPathCoordIdx")?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out var to)&&
               from>=0&&to<points&&from<to){a=from;b=to;}
            var last=steps.LastOrDefault();
            if(last is not null&&move=="KEEP"&&name.Length>0&&last.Name==name&&last.ToIndex is not null&&last.ToIndex==a)
            {
                steps[^1]=last with { ToIndex=b, Meters=last.Meters is { } prev&&d is { } next ? prev+next : null};
            }
            else steps.Add(new(name,action,d,a,b));
        }
        return steps.ToArray();
    }

    private static double[]?[] CompactPoints(XElement node)
    {
        if(Attr(node,"decimal")!="."||Attr(node,"cs")!=","||Attr(node,"format")!="x,y")return [];
        var pairs=node.Value.Split((char[]?)null,2501,StringSplitOptions.RemoveEmptyEntries);
        if(pairs.Length>=2501)return [];
        return pairs.Select(p=>
        {
            var values=p.Split(',',3);
            return values.Length==2?Point(values[0],values[1]):null;
        }).ToArray();
    }

    private static JourneyMode? ReadMode(XElement part,XElement? means)
    {
        if(Attr(means,"type") is "99" or "100"||Attr(means,"productName") is "Fussweg" or "Fußweg")return JourneyMode.Walk;
        if(Attr(part,"type")!="PT")return null;
        return Attr(means,"motType") switch
        {
            "2"=>JourneyMode.Metro, "3" or "4"=>JourneyMode.Tram,
            "5" or "6" or "7" or "10"=>JourneyMode.Bus, "0" or "1"=>JourneyMode.Rail,
            _=>JourneyMode.Transit
        };
    }

    private static bool Matches(XElement? node,JourneyPoint requested)
    {
        if(node is null)return false;
        if(requested.Type is "stopID" or "verifiedStop")return Attr(node,"stopID")==requested.Value;
        if(requested.Type=="any")return InVienna(node);
        var intended=requested.Value.Split(':');
        // EFA snaps a looked-up location to an actual public pedestrian edge.
        return intended.Length==3&&Coordinates(intended[0],intended[1],out var x,out var y)&&
            Coordinates(Attr(node,"x"),Attr(node,"y"),out var actualX,out var actualY)&&
            Math.Abs(x-actualX)<0.0015&&Math.Abs(y-actualY)<0.001&&InVienna(node);
    }

    private static bool Coordinates(string? x,string? y,out double lon,out double lat)
    {
        lon=lat=0;
        return double.TryParse(x,NumberStyles.Float,CultureInfo.InvariantCulture,out lon)&&
           double.TryParse(y,NumberStyles.Float,CultureInfo.InvariantCulture,out lat)&&
           lon is >=16.05 and <=16.76&&lat is >=47.95 and <=48.45;
    }
    private static double[]? Point(string? x,string? y)
        => Coordinates(x,y,out var lon,out var lat)?[42+(lon-16.24)*2720,44+(48.32-lat)*4150]:null;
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
