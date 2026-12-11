using Linienlage.Core;
using Xunit;

namespace Linienlage.Tests;

public sealed class JourneyTests
{
    private static readonly DateTime Now=new(2026,12,11,15,0,0);
    private static readonly JourneyPoint A=new("any","Kärntner Straße 1, 1010 Wien"), B=new("any","Am Spitz");
    private const string Start="""<endpoint usage="origin" state="identified"><odvNameElem anyType="singlehouse" x="16.371949" y="48.207745" mapName="WGS84[DD.ddddd]" omc="49000001">Wien, Kärntner Straße  1</odvNameElem></endpoint>""";
    private const string End="""<endpoint usage="destination" state="identified"><odvNameElem anyType="stop" id="60200123" x="16.393122" y="48.252960" mapName="WGS84[DD.ddddd]" omc="49000001">Wien, Am Spitz</odvNameElem></endpoint>""";
    private static string Path=>"""<itdPathCoordinates><coordEllipsoid>WGS84</coordEllipsoid><coordType>GEO_DECIMAL</coordType><itdCoordinateBaseElemList><itdCoordinateBaseElem><x>16.371949</x><y>48.207745</y></itdCoordinateBaseElem><itdCoordinateBaseElem><x>16.393122</x><y>48.252960</y></itdCoordinateBaseElem></itdCoordinateBaseElemList></itdPathCoordinates>""";
    private static string Leg(int n,string means,string omc="49000001",string path="yes")=>$"""
        <itdPartialRoute type="PT" distance="500">
          <itdPoint usage="departure" nameWO="Start" omc="{omc}" x="16.371949" y="48.207745">
            <itdDateTime><itdDate year="2026" month="12" day="11"/><itdTime hour="15" minute="{n}"/></itdDateTime>
          </itdPoint>
          <itdPoint usage="arrival" nameWO="Ziel" omc="{omc}" x="16.393122" y="48.252960">
            <itdDateTime><itdDate year="2026" month="12" day="11"/><itdTime hour="15" minute="{n+3}"/></itdDateTime>
          </itdPoint>
          <itdMeansOfTransport {means}/>
          {(path=="yes"?Path:path)}
        </itdPartialRoute>
        """;
    private static string Response(string legs,string? end=null)
        => $"<journeyResponse>{Start}{end??End}<itdRouteList><itdRoute><itdPartialRouteList>{legs}</itdPartialRouteList></itdRoute></itdRouteList></journeyResponse>";

    [Fact]
    public void KeepsProviderGeometryAndRecognizesAllTransportModesIncludingPtWalk()
    {
        var result=JourneyReader.ReadAddress(Response(Leg(1,"type='99' productName='Fussweg'")+
            Leg(5,"motType='2' shortname='U3'")+Leg(10,"motType='4' shortname='31'")+
            Leg(15,"motType='5' shortname='33A'")+Leg(20,"motType='1' shortname='S80'")),A,B,Now);
        var trip=Assert.Single(result.Trips);
        Assert.Equal(new[]{JourneyMode.Walk,JourneyMode.Metro,JourneyMode.Tram,JourneyMode.Bus,JourneyMode.Rail},
            trip.Legs.Select(x=>x.Mode));
        Assert.All(trip.Legs,x=>Assert.Equal(2,x.Points.Length));
        Assert.Equal(500,trip.Legs[0].Meters);
        Assert.Equal(3,trip.Transfers);
    }

    [Fact]
    public void RequiresExplicitChoiceRatherThanRoutingToAFuzzyOrOutsideViennaMatch()
    {
        var result=JourneyReader.ReadAddress(Response(Leg(1,"motType='2' shortname='U3'")),A,new("any","Wrong"),Now);
        Assert.Empty(result.Trips);
        Assert.Equal("Wien, Am Spitz",Assert.Single(result.EndChoices).Label);
        var outside=JourneyReader.ReadAddress(Response(Leg(1,"motType='2' shortname='U3'"),End.Replace("49000001","99999999")),A,B,Now);
        Assert.True(outside.MissingEnd);
        var crossing=JourneyReader.ReadAddress(Response(Leg(1,"motType='2' shortname='U3'","99999999")),A,B,Now);
        Assert.Empty(crossing.Trips);
    }

    [Fact]
    public void ReadsOfficialCompactCoordinateStringsWithoutBridgingInvalidPairs()
    {
        const string prefix="""<itdPathCoordinates><coordEllipsoid>WGS84</coordEllipsoid><coordType>GEO_DECIMAL</coordType><itdCoordinateString decimal="." cs="," ts="&amp;#x20;" format="x,y">""";
        const string suffix="</itdCoordinateString></itdPathCoordinates>";
        JourneyLeg Parse(string coordinates)
        {
            var result=JourneyReader.ReadAddress(Response(Leg(1,"motType='2' shortname='U3'",path:prefix+coordinates+suffix)),A,B,Now);
            return Assert.Single(Assert.Single(result.Trips).Legs);
        }
        Assert.Equal(2,Parse("16.371949,48.207745 16.393122,48.252960").Points.Length);
        Assert.Empty(Parse("16.371949,48.207745 invalid 16.393122,48.252960").Points);
    }

    [Fact]
    public void FindsAnUpcomingTripAfterFourExpiredAlternatives()
    {
        var items=new[]{1,2,3,4,12}.Select(n=>$"<itdRoute><itdPartialRouteList>{Leg(n,"motType='2' shortname='U4'")}</itdPartialRouteList></itdRoute>");
        var xml=$"<journeyResponse>{Start}{End}<itdRouteList>{string.Concat(items)}</itdRouteList></journeyResponse>";
        var trip=Assert.Single(JourneyReader.ReadAddress(xml,A,B,Now.AddMinutes(10)).Trips);
        Assert.Equal(Now.AddMinutes(12),trip.Departure);
    }

    [Fact]
    public void ReadsOfficialFootDirectionsAndDoesNotInventInvalidGeometry()
    {
        const string directions="""
         <itdITPathDescription><itdITPathDescriptionList>
          <itdITPathDescriptionElem><streetname>Obere Bahngasse</streetname><turningManoeuvre>TURN</turningManoeuvre><turnDirection>LEFT</turnDirection><distance>95</distance><fromPathCoordIdx>0</fromPathCoordIdx><toPathCoordIdx>1</toPathCoordIdx></itdITPathDescriptionElem>
          <itdITPathDescriptionElem><streetname>Fasangasse</streetname><turningManoeuvre>TURN</turningManoeuvre><turnDirection>SLIGHT_RIGHT</turnDirection><distance>39</distance><fromPathCoordIdx>1</fromPathCoordIdx><toPathCoordIdx>99</toPathCoordIdx></itdITPathDescriptionElem>
          <itdITPathDescriptionElem><streetname>Einstieg U-Bahn</streetname><turningManoeuvre>ENTER</turningManoeuvre><turnDirection>UNKNOWN</turnDirection><distance>0</distance><fromPathCoordIdx>1</fromPathCoordIdx><toPathCoordIdx>1</toPathCoordIdx></itdITPathDescriptionElem>
         </itdITPathDescriptionList></itdITPathDescription>
         """;
        var leg=Leg(1,"type='100' productName='Fussweg'").Replace("</itdPartialRoute>",directions+"</itdPartialRoute>");
        var read=Assert.Single(Assert.Single(JourneyReader.ReadAddress(Response(leg),A,B,Now).Trips).Legs);
        Assert.Equal(3,read.WalkSteps.Length);
        Assert.Equal(new JourneyWalkStep("Obere Bahngasse","Links",95,0,1),read.WalkSteps[0]);
        Assert.Equal(new JourneyWalkStep("Fasangasse","Leicht rechts",39,null,null),read.WalkSteps[1]);
        Assert.Equal("",read.WalkSteps[2].Action);
    }

    [Fact]
    public void MissingGeometryIsNotInventedAndMalformedPathIsNotConnectedAcrossAGap()
    {
        var result=JourneyReader.ReadAddress(Response(Leg(1,"motType='2' shortname='U3'",path:Path.Replace("48.207745","bogus"))),A,B,Now);
        var leg=Assert.Single(Assert.Single(result.Trips).Legs);
        Assert.Empty(leg.Points);
        Assert.NotNull(leg.StartPoint);
    }
}
