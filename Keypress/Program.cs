using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Keypress;
internal static class Program
{
    [STAThread] public static void Main(string[] args)
    {
        if (args is ["--self-test"]) { SelfTest.Run(); return; }
        var builder = AppBuilder.Configure<App>().UseSkia();
        if (OperatingSystem.IsMacOS()) builder.UseAvaloniaNative();
        else if (OperatingSystem.IsWindows()) builder.UseWin32();
        else throw new PlatformNotSupportedException();
        builder.StartWithClassicDesktopLifetime(args);
    }
}
internal sealed class App : Application
{
    public override void Initialize() { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new KeyWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
internal sealed class KeyWindow : Window
{
    private static readonly IBrush Ink = Brush.Parse("#EDECE6"), Muted = Brush.Parse("#ABB0A8"),
        Accent = Brush.Parse("#CDDFAB"), Surface = Brush.Parse("#212623"), Line = Brush.Parse("#3D4640");
    private readonly ComboBox algorithm = new() { ItemsSource = new[] { "ECDSA · P-256", "RSA · 3072-bit" }, SelectedIndex = 0, MinWidth = 210 };
    private readonly TextBox password = new() { PasswordChar = '●', Watermark = "At least 12 characters", MaxLength = 256 };
    private readonly TextBox repeat = new() { PasswordChar = '●', Watermark = "Repeat passphrase", MaxLength = 256 };
    private readonly TextBox publicKey = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 140,
        FontFamily = new FontFamily("monospace"), FontSize = 12, Watermark = "Your public key will appear here" };
    private readonly SelectableTextBlock fingerprint = new() { Text = "Not generated", Foreground = Muted, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), FontSize = 13 };
    private readonly Button generate = new() { Content = "Generate key pair", Background = Accent, Foreground = Brushes.Black, Padding = new Thickness(18,10) };
    private readonly Button save = new() { Content = "Export PEM files", IsEnabled = false };
    private readonly Button copy = new() { Content = "Copy public key", IsEnabled = false };
    private readonly TextBlock status = Label("Nothing is sent over the network.", 13, Muted);
    private Pair? pair;
    private bool closed;
    public KeyWindow()
    {
        Title = "Keypress"; Width = 690; Height = 750; MinWidth = 430; MinHeight = 550;
        Background = Brush.Parse("#171B18");
        var root = new StackPanel { Margin = new Thickness(32), Spacing = 16, MaxWidth = 720 };
        root.Children.Add(Label("KEYPRESS   /   OFFLINE CRYPTOGRAPHY", 12, Accent));
        root.Children.Add(Label("Make a key pair.", 37, Ink, FontWeight.SemiBold));
        root.Children.Add(Label("Public keys can be shared. The private key is exported only as a passphrase-encrypted file.", 14, Muted));
        var setup = new StackPanel { Spacing = 9 };
        setup.Children.Add(Label("01  /  GENERATE", 12, Accent));
        setup.Children.Add(Field("Algorithm", algorithm)); setup.Children.Add(Field("Passphrase",password)); setup.Children.Add(Field("Confirm passphrase",repeat));
        setup.Children.Add(generate); root.Children.Add(Panel(setup));
        var results = new StackPanel { Spacing = 9 };
        results.Children.Add(Label("02  /  PUBLIC KEY", 12, Accent));
        results.Children.Add(fingerprint); results.Children.Add(publicKey);
        results.Children.Add(new WrapPanel { ItemSpacing = 10, Children = { copy, save } });
        root.Children.Add(Panel(results)); root.Children.Add(status);
        Content = new ScrollViewer { Content = root };
        generate.Click += async (_,_) => await Generate();
        copy.Click += async (_,_) => { if (pair is null || Clipboard is null) return; try { await Clipboard.SetTextAsync(pair.PublicPem); Status("Public key copied."); } catch { Status("Could not access the clipboard.", true); } };
        save.Click += async (_,_) => await Save();
        Closed += (_,_) => { closed = true; DropPair(); password.Text = repeat.Text = ""; };
    }
    private async Task Generate()
    {
        var passphrase = password.Text ?? "";
        if (passphrase.Length < 12 || passphrase != repeat.Text) { Status("Enter matching passphrases of at least 12 characters.",true); return; }
        DropPair();
        password.Text = repeat.Text = ""; generate.IsEnabled = false; Status("Generating locally…");
        var rsa = algorithm.SelectedIndex == 1;
        try
        {
            var next = await Task.Run(() => KeyService.Generate(rsa, passphrase));
            if (closed) { next.Dispose(); return; }
            pair = next; publicKey.Text = next.PublicPem; fingerprint.Text = next.Fingerprint;
            copy.IsEnabled = save.IsEnabled = true; Status("Keys ready. Export the encrypted pair before closing this window.");
        }
        catch (System.Security.Cryptography.CryptographicException) { Status("The system could not generate this key.",true); }
        finally { generate.IsEnabled = true; }
    }
    private async Task Save()
    {
        if (pair is null || !StorageProvider.CanPickFolder) { Status("No folder picker available.",true); return; }
        generate.IsEnabled = save.IsEnabled = false;
        try
        {
            var choices = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = "Choose a local folder for the key pair" });
            if (choices.Count == 0 || pair is null) return;
            var target = choices[0].TryGetLocalPath();
            if (target is null) { Status("Choose a local filesystem folder.",true); return; }
            var output = KeyService.Export(pair,target);
            Status("Saved public.pem and encrypted private.pem in " + Path.GetFileName(output) + ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { Status("Export failed. Choose a writable local folder with permission support.",true); }
        finally { generate.IsEnabled = true; save.IsEnabled = pair is not null; }
    }
    private void DropPair() { pair?.Dispose(); pair=null; save.IsEnabled=copy.IsEnabled=false; publicKey.Text=""; fingerprint.Text="Not generated"; }
    private void Status(string message,bool error=false) { status.Text=message; status.Foreground=error?Brush.Parse("#F2AE9C"):Muted; }
    private static Border Panel(Control content) => new() { Background=Surface, BorderBrush=Line, BorderThickness=new Thickness(1), Padding=new Thickness(16), Child=content, CornerRadius=new CornerRadius(8) };
    private static StackPanel Field(string title, Control field) => new() { Spacing=4, Children={Label(title,13,Ink),field} };
    private static TextBlock Label(string text,double size,IBrush color,FontWeight weight=FontWeight.Normal) => new() { Text=text, Foreground=color, FontSize=size, TextWrapping=TextWrapping.Wrap, FontWeight=weight };
}
