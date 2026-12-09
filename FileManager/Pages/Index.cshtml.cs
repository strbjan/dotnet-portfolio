using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FileManager.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class IndexModel : PageModel
{
    [BindProperty]
    public string? Folder { get; set; }
    public DiskReport? Report { get; private set; }
    public string? Error { get; private set; }

    public IActionResult OnPost(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Folder) || !Path.IsPathFullyQualified(Folder.Trim()))
        {
            Error = "Enter an absolute path to a local folder.";
            return Page();
        }

        // Reject Windows UNC and device paths. This is a local-drive demo, not a network scanner.
        if (OperatingSystem.IsWindows() && Folder.Trim().Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal))
        {
            Error = "Select a local drive path rather than a network or device path.";
            return Page();
        }

        try
        {
            Report = DiskScanner.Scan(Folder.Trim(), cancellationToken);
        }
        catch (ArgumentException ex) { Error = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Error = "That folder could not be opened. Check the path and your access to it.";
        }
        return Page();
    }

    public static string Size(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        var index = 0;
        double display = bytes;
        while (display >= 1024 && index < units.Length - 1)
        {
            display /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{display:0.##} {units[index]}";
    }
}
