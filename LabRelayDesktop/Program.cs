using System.Diagnostics;
using Avalonia;
using LabRelay;

namespace LabRelayDesktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args is ["--service",var parent])
            return RunService(int.Parse(parent)).GetAwaiter().GetResult();
        if(args is ["--verify",var proof])
            return VerifyAsync(proof).GetAwaiter().GetResult();
        return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    }

    private static async Task<int> RunService(int parentId)
    {
        using var owner = Process.GetProcessById(parentId);
        using var stop = new CancellationTokenSource();
        var watching = WatchOwnerAsync(owner,stop);
        try { await RelayHost.RunAsync(["--urls","http://127.0.0.1:0"],stop.Token); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        finally { await stop.CancelAsync(); await watching; }
        return 0;
    }

    private static async Task WatchOwnerAsync(Process owner,CancellationTokenSource stop)
    {
        try { await owner.WaitForExitAsync(stop.Token); await stop.CancelAsync(); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
    }

    private static async Task<int> VerifyAsync(string output)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await using var scenario = await DemoSession.StartAsync(timeout.Token);
            var results = new List<string>();
            await scenario.RunAsync(step => { results.Add($"{step.Number}. {step.Title} | {step.MessageId}"); },TimeSpan.Zero,timeout.Token);
            await File.WriteAllLinesAsync(output,results,timeout.Token);
            return results.Count==4 ? 0 : 1;
        }
        catch(Exception ex)
        {
            await File.WriteAllTextAsync(output,ex.ToString());
            return 1;
        }
    }
}
