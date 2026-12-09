using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using LabRelay;

namespace LabRelayDesktop;

public sealed partial class MainWindow : Window
{
    private static readonly IBrush Mint = Brush.Parse("#85F4D6");
    private static readonly IBrush Amber = Brush.Parse("#FFC47F");
    private static readonly IBrush Slate = Brush.Parse("#53768A");
    private static readonly IBrush Ink = Brush.Parse("#EBF4F7");
    private static readonly IBrush Muted = Brush.Parse("#A9BACC");
    private readonly Dictionary<int,DemoStep> history = [];
    private readonly CancellationTokenSource closed = new();
    private TaskCompletionSource? runSettled;
    private DemoStep? view;
    private bool receiverTab;
    private Button[] Steps => [StepOne,StepTwo,StepThree,StepFour];

    public MainWindow() => InitializeComponent();

    private async void RunDemo(object? sender,RoutedEventArgs e)
    {
        if(!RunButton.IsEnabled)return;
        runSettled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        RunButton.IsEnabled=false;
        RunButton.Content="Experiment running";
        history.Clear();
        view=null;
        foreach(var step in Steps){step.IsEnabled=false;step.Classes.Remove("active");}
        StageLabel.Text="STARTING SERVICES";
        StageTitle.Text="Booting lab and practice";
        StageDetail.Text="Opening two private loopback endpoints and creating fresh synthetic databases.";
        LabValue.Text=HttpValue.Text=PracticeValue.Text="Standby";
        LabValue.Foreground=HttpValue.Foreground=PracticeValue.Foreground=Ink;
        LabDetail.Text="Durable send intent"; HttpDetail.Text="Retries keep the same ID"; PracticeDetail.Text="Separate SQLite database";
        MessageId.Text="Waiting for first message";
        SignalLabel.Text="STARTING LOCAL SERVICES";
        UpdateSignal(false);
        UpdateControls();
        RenderEvidence();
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
            UpdateControls();
        }
    }

    private void ShowStep(object? sender,RoutedEventArgs e)
    {
        if(sender is Button {Tag: string tag} && int.TryParse(tag,out var n) && history.TryGetValue(n,out var step))Render(step);
    }

    private void PreviousStep(object? sender,RoutedEventArgs e) => MoveStep(-1);
    private void NextStep(object? sender,RoutedEventArgs e) => MoveStep(1);
    private void MoveStep(int offset)
    {
        if(view is not null && history.TryGetValue(view.Number+offset,out var step))Render(step);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.KeyModifiers==KeyModifiers.None && e.Key is Key.Left or Key.Right && RunButton.IsEnabled && view is not null)
        {
            MoveStep(e.Key==Key.Right?1:-1);
            e.Handled=true;
        }
        base.OnKeyDown(e);
    }

    private void UpdateControls()
    {
        PreviousButton.IsEnabled=view is not null && history.ContainsKey(view.Number-1);
        NextButton.IsEnabled=view is not null && history.ContainsKey(view.Number+1);
        CopyButton.IsEnabled=SenderButton.IsEnabled=ReceiverButton.IsEnabled=view is not null;
        CopyButton.Content="Copy ID";
    }

    private async void CopyId(object? sender,RoutedEventArgs e)
    {
        var clipboard=TopLevel.GetTopLevel(this)?.Clipboard;
        if(view is null || clipboard is null)return;
        try { await clipboard.SetTextAsync(view.MessageId); CopyButton.Content="Copied"; }
        catch(Exception e2) when(e2 is InvalidOperationException or System.Runtime.InteropServices.COMException)
        { CopyButton.Content="Unavailable"; }
    }

    private void Render(DemoStep step)
    {
        view=step;
        for(var i=0;i<Steps.Length;i++)Steps[i].Classes.Set("active",i+1==step.Number);
        StageLabel.Text=$"CHECKPOINT {step.Number:00} / 04";
        StageTitle.Text=step.Title;
        StageDetail.Text=step.Explanation;
        MessageId.Text=step.MessageId;
        var message=DispatchFor(step);
        var attempts=AttemptsFor(step);
        var applied=ReceiptFor(step);
        LabValue.Text=step.Number==3 ? "ACK unconfirmed" : message.State switch { "retry"=>"Queued for retry", "delivered"=>"Delivered", _=>message.State };
        LabValue.Foreground=step.Number is 1 or 3 ? Amber : Mint;
        LabDetail.Text=$"Revision {message.Revision}  /  {attempts.Length} attempt(s)";
        HttpValue.Text=step.Number switch { 1=>"HTTP 503",2=>"Acknowledged",3=>"ACK timeout",_=>"Duplicate ACK" };
        HttpValue.Foreground=step.Number is 1 or 3 ? Amber : Mint;
        HttpDetail.Text=step.Number switch {1=>"Receiver temporarily unavailable",2=>"Matching acknowledgement",3=>"Caller cannot confirm the write",_=>"Same message ID recognized"};
        PracticeValue.Text=applied is not null ? "One application" : "No application";
        PracticeValue.Foreground=applied is not null ? Mint : Ink;
        PracticeDetail.Text=applied is not null ? $"Revision {message.Revision}  /  {applied.DuplicateAcks} duplicate ACK(s)" : $"Revision {message.Revision} not applied";
        SignalLabel.Text=step.Number switch {
            1=>"OUTBOUND / HTTP 503",
            2=>"ROUND TRIP / CONFIRMED",
            3=>"OUTBOUND COMMITTED / RETURN ACK LOST",
            _=>"SAME MESSAGE ID / CONFIRMED"
        };
        UpdateSignal(true);
        UpdateControls();
        RenderEvidence();
    }

    private void ResizeSignal(object? sender,SizeChangedEventArgs e) => UpdateSignal(false);
    private void ChangeMotion(object? sender,RoutedEventArgs e) => UpdateSignal(false);
    private void UpdateSignal(bool animate)
    {
        if(SignalTrack is null || SignalPacket.RenderTransform is not TranslateTransform packet)return;
        var width=SignalTrack.Bounds.Width;
        var step=view?.Number ?? 0;
        var animated=animate && ReduceMotion?.IsChecked!=true;
        packet.Transitions=animated ? new Transitions {
            new DoubleTransition { Property=TranslateTransform.XProperty,Duration=TimeSpan.FromMilliseconds(560),Easing=new CubicEaseOut() }
        } : null;
        Canvas.SetLeft(LabNode,width*.02);
        Canvas.SetLeft(HttpNode,width*.5-6);
        Canvas.SetLeft(PracticeNode,width*.98-13);
        SignalLine.Margin=new Thickness(width*.02+6,0,width*.02+6,0);
        SignalLine.Background=step==0 ? Slate : step is 1 or 3 ? Amber : Mint;
        HttpNode.Stroke=step==0 ? Slate : SignalLine.Background;
        PracticeNode.Stroke=step<=1 ? Slate : Mint;
        SignalPacket.IsVisible=step>0;
        SignalPacket.Background=step is 1 or 3 ? Amber : Mint;
        packet.X=width*(step switch {1=>.47,2=>.94,3=>.77,4=>.94,_=>.025})-4;
    }

    private static Dispatch DispatchFor(DemoStep step) => step.Snapshot.Lab.Messages.Single(x=>x.MessageId==step.MessageId);
    private static DispatchAttempt[] AttemptsFor(DemoStep step) =>
        step.Snapshot.Lab.Attempts.Where(x=>x.MessageId==step.MessageId).OrderBy(x=>x.Number).ToArray();
    private static PracticeReceipt? ReceiptFor(DemoStep step) =>
        step.Snapshot.Practice?.Applications.SingleOrDefault(x=>x.MessageId==step.MessageId);

    private void ShowSender(object? sender,RoutedEventArgs e){receiverTab=false;RenderEvidence();}
    private void ShowReceiver(object? sender,RoutedEventArgs e){receiverTab=true;RenderEvidence();}
    private void RenderEvidence()
    {
        SenderButton.Classes.Set("active",!receiverTab);
        ReceiverButton.Classes.Set("active",receiverTab);
        EvidenceRows.Children.Clear();
        if(view is null)
        {
            EvidenceRows.Children.Add(new TextBlock{Text="Start the experiment to see timestamped evidence from both sides.",Classes={"muted"}});
            return;
        }
        if(receiverTab)
        {
            var receipt=ReceiptFor(view);
            var text=receipt is null ? "No committed row for this message at the selected checkpoint."
                : $"Revision {receipt.Revision} · {receipt.DuplicateAcks} duplicate ACK(s) · {receipt.Report.Results.Length} synthetic observations.";
            EvidenceRows.Children.Add(EvidenceRow(receipt is null?"NO ROW":"SQLITE COMMIT",receipt?.Applied,text,receipt is not null));
            return;
        }
        foreach(var attempt in AttemptsFor(view))
        {
            var succeeded=attempt.Outcome is "applied" or "already-applied";
            var name=attempt.Outcome switch {
                "already-applied"=>"DUPLICATE ACK", "applied"=>"APPLIED", "ack-timeout"=>"TIMEOUT",
                "unavailable"=>"HTTP 503", _=>attempt.Outcome.ToUpperInvariant()
            };
            EvidenceRows.Children.Add(EvidenceRow($"{attempt.Number:00} / {name}",attempt.At,attempt.Detail,succeeded));
        }
    }

    private static Border EvidenceRow(string label,DateTimeOffset? at,string detail,bool success)
    {
        var grid=new Grid {ColumnDefinitions=new ColumnDefinitions("158,*"),ColumnSpacing=11};
        grid.Children.Add(new TextBlock{Text=label,FontWeight=FontWeight.Bold,FontSize=11,Foreground=success?Mint:Amber,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center});
        var narrative=new TextBlock {
            Text=(at is null?"":$"{at.Value.ToUniversalTime():HH:mm:ss.fff} UTC   ")+detail,
            Foreground=Muted,FontSize=12,TextWrapping=TextWrapping.Wrap
        };
        Grid.SetColumn(narrative,1);
        grid.Children.Add(narrative);
        return new Border { Background=Brush.Parse("#101A27"),CornerRadius=new CornerRadius(7),Padding=new Thickness(10,8),Child=grid };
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
