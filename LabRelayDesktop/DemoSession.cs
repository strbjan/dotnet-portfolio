using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using LabRelay;

namespace LabRelayDesktop;

internal sealed record Snapshot(OutboxView Lab, PracticeView? Practice);
internal sealed record DemoStep(int Number,string Title,string Explanation,string MessageId, Snapshot Snapshot);
internal sealed class DemoSession : IAsyncDisposable
{
    private readonly string working = Directory.CreateTempSubdirectory("LabRelayDesktop-").FullName;
    private readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly List<Process> children = [];
    private HttpClient lab = null!;

    public static async Task<DemoSession> StartAsync(CancellationToken cancellation)
    {
        var session = new DemoSession();
        try
        {
            var practice = await session.LaunchAsync("practice",null,cancellation);
            var lab = await session.LaunchAsync("lab",practice,cancellation);
            session.lab = new HttpClient(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false })
                { BaseAddress = new Uri(lab), Timeout = TimeSpan.FromSeconds(4) };
            using var unauthorized = await session.lab.GetAsync("health",cancellation);
            if(unauthorized.StatusCode != HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("The private API did not require a session key.");
            session.lab.DefaultRequestHeaders.Add(RelayHost.DesktopHeader,session.token);
            using var health = await session.lab.GetAsync("health",cancellation);
            health.EnsureSuccessStatusCode();
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private async Task<string> LaunchAsync(string role,string? practice,CancellationToken cancellation)
    {
        var ready = Path.Combine(working,role+".ready");
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
        var start = new ProcessStartInfo(executable) { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=working };
        if(Path.GetFileNameWithoutExtension(executable) == "dotnet")
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--service"); start.ArgumentList.Add(Environment.ProcessId.ToString());
        start.Environment["LABRELAY_ROLE"] = role;
        start.Environment["LABRELAY_DB"] = Path.Combine(working,role+".db");
        start.Environment["LABRELAY_READY_FILE"] = ready;
        start.Environment["LABRELAY_DESKTOP_TOKEN"] = token;
        if(practice is not null)start.Environment["LABRELAY_PRACTICE_URL"] = practice;
        var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {role}.");
        children.Add(child);
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellation.ThrowIfCancellationRequested();
            if(child.HasExited)throw new InvalidOperationException($"The {role} service stopped ({child.ExitCode}).");
            if(File.Exists(ready))
            {
                var address = await File.ReadAllTextAsync(ready,cancellation);
                if(Uri.TryCreate(address,UriKind.Absolute,out var location) && location.Host=="127.0.0.1" && location.Port>0 && location.Scheme=="http")
                    return location.AbsoluteUri;
                throw new InvalidOperationException($"Invalid local address for {role}.");
            }
            await Task.Delay(70,cancellation);
        }
        throw new TimeoutException($"The {role} service did not start in time.");
    }

    public async Task RunAsync(Action<DemoStep> report,TimeSpan pace,CancellationToken cancellation)
    {
        var batch = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var key = "demo-lab-"+batch;
        PracticeReceipt[] Applications(Snapshot state,int revision) =>
            state.Practice?.Applications.Where(x=>x.ReportKey==key && x.Revision==revision).ToArray() ?? [];
        Dispatch? Row(Snapshot state,int revision) => state.Lab.Messages.FirstOrDefault(x=>x.ReportKey==key && x.Revision==revision);
        bool Attempt(Snapshot state,int revision,string outcome) =>
            state.Lab.Attempts.Any(x=>x.MessageId==Row(state,revision)?.MessageId && x.Outcome==outcome);
        async Task<DemoStep> Capture(int number,int revision,string title,string explanation,Func<Snapshot,bool> check)
        {
            var state=await UntilAsync(check,cancellation);
            var step=new DemoStep(number,title,explanation,Row(state,revision)!.MessageId,state);
            report(step);
            await Task.Delay(pace,cancellation);
            return step;
        }

        await PostAsync("api/transport/fault/offline",cancellation);
        await PostAsync($"api/transport/scenarios/{batch}/final",cancellation);
        var queued=await Capture(1,1,"Practice offline","The lab committed the receipt and outbox row together. The practice returned HTTP 503; no application exists yet.",
            s=> Row(s,1)?.State=="retry" && Attempt(s,1,"unavailable") && s.Practice is not null && Applications(s,1).Length==0);

        await PostAsync("api/transport/fault/online",cancellation);
        await ExpediteAsync(queued.MessageId,cancellation);
        await Capture(2,1,"Delivery recovered","The worker retried the same message ID. The practice committed revision 1 and acknowledged it.",
            s=> Row(s,1)?.State=="delivered" && Applications(s,1).Length==1);

        await PostAsync("api/transport/fault/drop-next-ack",cancellation);
        await PostAsync($"api/transport/scenarios/{batch}/corrected",cancellation);
        var timeout=await Capture(3,2,"Commit succeeded. ACK lost.","The practice already saved revision 2, but the sender timed out. A timeout does not tell you whether the write happened.",
            s=> Row(s,2)?.State=="retry" && Attempt(s,2,"ack-timeout") && Applications(s,2).Length==1);

        await ExpediteAsync(timeout.MessageId,cancellation);
        await Capture(4,2,"Retry acknowledged. No duplicate.","The receiver recognized the stable message ID. One receiver-side application for revision 2, even though the network call was repeated.",
            s=> Row(s,2)?.State=="delivered" && Attempt(s,2,"already-applied") &&
                Applications(s,2) is [{DuplicateAcks: > 0}]);
    }

    private async Task<Snapshot> UntilAsync(Func<Snapshot,bool> check,CancellationToken cancellation)
    {
        var clock=Stopwatch.StartNew();
        while(clock.Elapsed<TimeSpan.FromSeconds(15))
        {
            var snapshot=await lab.GetFromJsonAsync<Snapshot>("api/transport",cancellation);
            if(snapshot is not null && check(snapshot))return snapshot;
            await Task.Delay(100,cancellation);
        }
        throw new TimeoutException("The expected delivery evidence did not arrive.");
    }

    private async Task PostAsync(string route,CancellationToken cancellation)
    {
        using var response=await lab.PostAsJsonAsync(route,new { },cancellation);
        response.EnsureSuccessStatusCode();
    }

    private async Task ExpediteAsync(string message,CancellationToken cancellation)
    {
        using var response=await lab.PostAsJsonAsync("api/transport/retry/"+message,new { },cancellation);
        if(response.StatusCode!=HttpStatusCode.Conflict)response.EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        lab?.Dispose();
        foreach(var child in children.AsEnumerable().Reverse())
        {
            try
            {
                if(!child.HasExited)child.Kill(entireProcessTree:true);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
            finally { child.Dispose(); }
        }
        try { Directory.Delete(working,recursive:true); }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
    }

}
