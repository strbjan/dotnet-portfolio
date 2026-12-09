using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LabRelayDesktop;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<int,DemoStep> history = [];
    private readonly CancellationTokenSource closed = new();
    private TaskCompletionSource? runSettled;
    private Button[] Steps => [StepOne,StepTwo,StepThree,StepFour];

    public MainWindow() => InitializeComponent();

    private async void RunDemo(object? sender,RoutedEventArgs e)
    {
        if(!RunButton.IsEnabled)return;
        runSettled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        RunButton.IsEnabled=false;
        RunButton.Content="Experiment running";
        history.Clear();
        foreach(var step in Steps){step.IsEnabled=false;step.Classes.Remove("active");}
        StageLabel.Text="STARTING SERVICES";
        StageTitle.Text="Booting lab and practice";
        StageDetail.Text="Opening two private loopback endpoints and creating fresh synthetic databases.";
        LabValue.Text=HttpValue.Text=PracticeValue.Text="Standby";
        LabDetail.Text="Durable send intent"; HttpDetail.Text="Retries keep the same ID"; PracticeDetail.Text="Separate SQLite database";
        MessageId.Text="Waiting for first message";
        AttemptTrace.Text="No attempts yet.";
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await using var scenario=await DemoSession.StartAsync(timeout.Token);
            await scenario.RunAsync(step => {
                history.Add(step.Number,step);
                Steps[step.Number-1].IsEnabled=true;
                Render(step);
            },TimeSpan.FromSeconds(1.6),timeout.Token);
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        catch(Exception ex)
        {
            StageLabel.Text="RUN INTERRUPTED";
            StageTitle.Text="The experiment stopped early";
            StageDetail.Text=ex is OperationCanceledException ? "A local service did not respond in time. Try a new run." : ex.Message;
        }
        finally
        {
            RunButton.Content="Run again  ↻";
            RunButton.IsEnabled=true;
            runSettled.TrySetResult();
        }
    }

    private void ShowStep(object? sender,RoutedEventArgs e)
    {
        if(sender is Button {Tag: string tag} && int.TryParse(tag,out var n) && history.TryGetValue(n,out var step))Render(step);
    }

    private void Render(DemoStep step)
    {
        for(var i=0;i<Steps.Length;i++)Steps[i].Classes.Set("active",i+1==step.Number);
        StageLabel.Text=$"CHECKPOINT {step.Number:00} / 04";
        StageTitle.Text=step.Title;
        StageDetail.Text=step.Explanation;
        MessageId.Text=step.MessageId;
        var message=step.Snapshot.Lab.Messages.Single(x=>x.MessageId==step.MessageId);
        var attempts=step.Snapshot.Lab.Attempts.Where(x=>x.MessageId==step.MessageId).OrderBy(x=>x.Number).ToArray();
        var applied=step.Snapshot.Practice?.Applications.Where(x=>x.MessageId==step.MessageId).ToArray() ?? [];
        LabValue.Text=step.Number==3 ? "ACK unconfirmed" : message.State switch { "retry"=>"Queued for retry", "delivered"=>"Delivered", _=>message.State };
        LabDetail.Text=$"Revision {message.Revision}  /  {attempts.Length} attempt(s)";
        HttpValue.Text=step.Number switch { 1=>"HTTP 503",2=>"Acknowledged",3=>"ACK timeout",_=>"Duplicate ACK" };
        HttpDetail.Text=step.Number switch {1=>"Receiver temporarily unavailable",2=>"Matching acknowledgement",3=>"Caller cannot confirm the write",_=>"Same message ID recognized"};
        PracticeValue.Text=applied.Length==1 ? "One application" : "No application";
        PracticeDetail.Text=applied.Length==1 ? $"Revision {message.Revision}  /  {applied[0].DuplicateAcks} duplicate ACK(s)" : $"Revision {message.Revision} not applied";
        AttemptTrace.Text=string.Join(Environment.NewLine,attempts.Select(x=>$"{x.Number:00}   {x.At:HH:mm:ss.fff} UTC   {x.Detail}"));
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if(runSettled?.Task is {IsCompleted:false} task)
        {
            e.Cancel=true;
            if(!closed.IsCancellationRequested)
            {
                closed.Cancel();
                _=CloseAfterRunAsync(task);
            }
        }
        base.OnClosing(e);
    }

    private async Task CloseAfterRunAsync(Task task)
    {
        await task;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed.Dispose();
        base.OnClosed(e);
    }
}
