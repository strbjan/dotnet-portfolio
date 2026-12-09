using System.Text;
using System.Text.Json;

namespace LabRelay;

public record Scenario(string Id, string Title, string Description);
public static class Fixtures
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web){WriteIndented=true};
    public static readonly Scenario[] Scenarios =
    [
        new("final","Receive final report","Accept two observations and create revision 1."),
        new("duplicate","Replay the same message","Same business content; preserve the active revision."),
        new("broken","Break a result reference","Quarantine a bundle whose second Observation is absent."),
        new("corrected","Receive a correction","Change one value and promote revision 2."),
        new("mismatch","Swap a subject","Reject an Observation belonging to a different demo subject."),
        new("stale","Send an older correction","Reject a correction older than the active report."),
        new("invalid-json","Receive malformed JSON","Record a parsing issue without storing the raw message.")
    ];

    public static byte[] Payload(string id,string? batch=null)
    {
        if (id=="invalid-json") return Encoding.UTF8.GetBytes("""{"resourceType":"Bundle","entry":[""");
        var corrected = id is "corrected" or "stale";
        var status = corrected?"corrected":"final";
        var patient = "Patient/demo-case-"+(batch??"17");
        var issued = id switch
        {
            "corrected" => "2026-03-04T10:13:00Z",
            "stale" => "2026-03-04T08:13:00Z",
            _ => "2026-03-04T09:13:00Z"
        };
        object Code(string code)=>new {coding=new[]{new {system=FhirInput.CodeSystem,code}}};
        var report = new
        {
            resourceType="DiagnosticReport",
            id="demo-report-"+(batch??"042"),
            identifier=new[]{new {system=FhirInput.SystemId,value="demo-lab-"+(batch??"042")}},
            status,
            code=Code("demo-panel"),
            subject=new {reference=patient},
            issued,
            result=new[]{new {reference="Observation/demo-a"},new {reference="Observation/demo-b"}}
        };
        object Observation(string key,decimal value,string subject) => new
        {
            resourceType="Observation",
            id="demo-"+key,
            status,
            code=Code("demo-analyte-"+key),
            subject=new {reference=subject},
            valueQuantity = new {value,unit="demo units"}
        };
        var first = new { resource=Observation("a",corrected?44.7m:42.1m,patient) };
        var second = new { resource=Observation("b",19.8m,id=="mismatch"?"Patient/demo-case-99":patient) };
        object[] entries = id=="broken"?[new {resource=report},first]:[new {resource=report},first,second];
        if (id=="duplicate") System.Array.Reverse(entries);
        return JsonSerializer.SerializeToUtf8Bytes(new {resourceType="Bundle",type="collection",entry=entries},Json);
    }
}
