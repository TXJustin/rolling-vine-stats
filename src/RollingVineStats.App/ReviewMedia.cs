using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace RollingVineStats.App;

/// <summary>
/// Keeps a copy of the photos and videos added to a review, without picking the files twice.
/// The review tab's "choose files" requests are taken over (Chromium DevTools protocol): the app shows the file
/// picker, hands the chosen files to Amazon's upload field exactly as if they had been picked there, and copies them
/// into "Review media\{ASIN}" in the data folder. If anything goes wrong the takeover is switched off for that tab,
/// so Amazon's own picker works as it always has.
/// </summary>
public sealed class ReviewMedia
{
    public const string FolderName = "Review media";

    private readonly CoreWebView2 _core;
    private readonly string _asin;
    private readonly string _folder;
    private readonly Func<bool, string[]?> _pickFiles;
    private readonly Action<string> _report;
    private bool _on;

    private ReviewMedia(CoreWebView2 core, string asin, string dataFolder, Func<bool, string[]?> pickFiles, Action<string> report)
    {
        _core = core;
        _asin = asin;
        _folder = MediaFolder(dataFolder, asin);
        _pickFiles = pickFiles;
        _report = report;
    }

    public static string MediaFolder(string dataFolder, string asin) => Path.Combine(dataFolder, FolderName, asin.ToUpperInvariant());

    /// <summary>The saved photos and videos for an item (empty if none).</summary>
    public static IReadOnlyList<string> SavedFiles(string dataFolder, string asin)
    {
        var dir = MediaFolder(dataFolder, asin);
        return Directory.Exists(dir) ? Directory.GetFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() : [];
    }

    /// <summary>
    /// Starts taking over file pickers in <paramref name="core"/>. <paramref name="pickFiles"/> shows the picker
    /// (argument: whether several files may be chosen) and returns the chosen paths, or null if cancelled.
    /// Returns null if the browser doesn't allow it; the page then simply uses its own picker.
    /// </summary>
    public static async Task<ReviewMedia?> AttachAsync(CoreWebView2 core, string asin, string dataFolder,
        Func<bool, string[]?> pickFiles, Action<string> report)
    {
        var media = new ReviewMedia(core, asin, dataFolder, pickFiles, report);
        try
        {
            core.GetDevToolsProtocolEventReceiver("Page.fileChooserOpened").DevToolsProtocolEventReceived += media.OnFileChooser;
            await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog", """{"enabled":true}""");
            media._on = true;
            // The setting doesn't survive loading a new page.
            core.NavigationCompleted += async (_, _) => { if (media._on) await media.ReenableAsync(); };
            return media;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task ReenableAsync()
    {
        try { await _core.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog", """{"enabled":true}"""); }
        catch (Exception) { await TurnOffAsync(); }
    }

    private async Task TurnOffAsync()
    {
        _on = false;
        try { await _core.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog", """{"enabled":false}"""); }
        catch (Exception) { /* the page is gone or the browser closed */ }
    }

    private async void OnFileChooser(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!_on) return;
        int? node = null;
        var multiple = false;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("backendNodeId", out var n) && n.TryGetInt32(out var id)) node = id;
            multiple = root.TryGetProperty("mode", out var m) && m.GetString() == "selectMultiple";
        }
        catch (JsonException) { }

        if (node is null)
        {
            // Not a normal upload field: give the page its own picker back.
            await TurnOffAsync();
            _report("Click the upload button again to choose your files. (They won't be saved to the app this time.)");
            return;
        }

        var files = _pickFiles(multiple);
        if (files is null || files.Length == 0) return;

        try
        {
            var args = JsonSerializer.Serialize(new { files, backendNodeId = node.Value });
            await _core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", args);
        }
        catch (Exception)
        {
            await TurnOffAsync();
            _report("Amazon's upload didn't accept the files from the app. Click the upload button again and choose them there; " +
                    "they won't be saved to the app this time.");
            return;
        }

        // Amazon has the files; now keep the copies (videos can be large, so off the UI thread).
        var saved = await Task.Run(() => SaveCopies(files));
        _report(saved.Failed == 0
            ? $"Saved {Count(saved.Copied, "file")} to the app's \"{FolderName}\\{_asin}\" folder."
            : $"Couldn't save {Count(saved.Failed, "file")} to the app's media folder; Amazon still has them.");
    }

    private (int Copied, int Failed) SaveCopies(string[] files)
    {
        int copied = 0, failed = 0;
        foreach (var file in files)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                var target = Path.Combine(_folder, Path.GetFileName(file));
                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) { copied++; continue; } // already saved
                for (var n = 2; File.Exists(target); n++)
                    target = Path.Combine(_folder, $"{Path.GetFileNameWithoutExtension(file)} ({n}){Path.GetExtension(file)}");
                File.Copy(file, target);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }
        return (copied, failed);
    }

    private static string Count(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}
