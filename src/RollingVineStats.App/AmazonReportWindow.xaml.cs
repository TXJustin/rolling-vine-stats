using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace RollingVineStats.App;

/// <summary>
/// Downloads the Vine itemized report (XLSX) from Amazon's Vine account page, the way a person would:
/// choose the year, then choose XLSX in the format drop-down. The download is caught and saved into the
/// data folder instead of showing the browser's save dialog.
/// </summary>
public partial class AmazonReportWindow : Window
{
    public sealed record Outcome(IReadOnlyList<string> Files, string? Problem, bool Cancelled);

    private readonly string _saveFolder;
    private readonly string _troubleFolder;
    private readonly CancellationTokenSource _cts = new();
    private TaskCompletionSource<string?>? _download;
    private bool _downloadStarted;
    private bool _finished;

    private AmazonReportWindow(string dataFolder)
    {
        _saveFolder = Path.Combine(dataFolder, "Amazon reports");
        _troubleFolder = Path.Combine(dataFolder, "Troubleshooting");
        InitializeComponent();
        // Start off-screen: the work happens without disturbing the user.
        Left = SystemParameters.VirtualScreenLeft - Width - 200;
        Top = SystemParameters.VirtualScreenTop;
    }

    /// <summary>Downloads the report for each year. Returns the saved files (some may be missing if a year failed).</summary>
    public static async Task<Outcome> RunAsync(string dataFolder, IReadOnlyList<int> years)
    {
        var w = new AmazonReportWindow(dataFolder);
        w.Show();
        try
        {
            return await w.RunCoreAsync(years);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or InvalidOperationException)
        {
            return new Outcome([], "The built-in browser couldn't start: " + ex.Message, false);
        }
        finally
        {
            w._finished = true;
            w.Close();
        }
    }

    private async Task<Outcome> RunCoreAsync(IReadOnlyList<int> years)
    {
        Message.Text = "Getting your itemized report from Amazon…";
        Directory.CreateDirectory(_saveFolder);
        await Web.EnsureCoreWebView2Async(await BrowserProfile.EnvironmentAsync());
        var core = Web.CoreWebView2;
        core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); };
        core.DownloadStarting += OnDownloadStarting;

        var files = new List<string>();
        string? problem = null;
        foreach (var year in years)
        {
            if (_cts.IsCancellationRequested) break;
            var (file, yearProblem) = await DownloadYearAsync(year);
            if (file is not null) files.Add(file);
            problem ??= yearProblem;
        }
        return new Outcome(files, problem, _cts.IsCancellationRequested);
    }

    private async Task<(string? File, string? Problem)> DownloadYearAsync(int year)
    {
        var core = Web.CoreWebView2;
        await NavigateAsync(AmazonPage.AccountUrl);

        if (AmazonPage.IsSignInPage(core.Source))
        {
            BringIntoView("Amazon wants you to sign in. Sign in below and the report will download by itself. " +
                          "(Automatic downloads can be turned off in Settings.)");
            while (AmazonPage.IsSignInPage(core.Source) && !_cts.IsCancellationRequested)
                await Delay(1000);
            if (_cts.IsCancellationRequested) return (null, null);
            Message.Text = "Thanks, getting your report…";
            await NavigateAsync(AmazonPage.AccountUrl);
        }

        _download = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloadStarted = false;

        // First try: set the drop-downs the way the page's own scripts expect.
        var yearResult = await EvalAsync(AmazonPage.SelectYearScript(year));
        if (Str(yearResult, "error") == "no-such-year")
            return (null, $"Amazon has no {year} report to download.");
        if (Bool(yearResult, "changed")) await Delay(2500); // the page may reload for the new year

        var fmt = await EvalAsync(AmazonPage.SelectXlsxScript);
        if (Str(fmt, "url") is { } url) core.Navigate(url);
        if (await WaitForDownloadAsync(6) is { } file1) return (file1, null);

        // Second try: open each drop-down and click the entry, like a person.
        if (Bool(yearResult, "changed")) // a different year was needed: choose it through the menu too
        {
            await EvalAsync(AmazonPage.OpenMenuScript(format: false));
            await Delay(700);
            await EvalAsync(AmazonPage.ClickMenuEntryScript($"^\\s*{year}\\s*$"));
            await Delay(2500);
        }
        if (await EvalAsync(AmazonPage.OpenMenuScript(format: true)) is { ValueKind: JsonValueKind.True })
        {
            await Delay(700);
            await EvalAsync(AmazonPage.ClickMenuEntryScript("xlsx|excel"));
            if (await WaitForDownloadAsync(10) is { } file2) return (file2, null);
        }

        // Last resort: show the page and let the user pick; the download is still caught and imported.
        await SaveDiagnosticsAsync();
        BringIntoView($"The report couldn't be picked automatically. At the bottom of this page, choose {year} and then XLSX; " +
                      "it will be imported as soon as it downloads.");
        if (await WaitForDownloadAsync(600) is { } file3) return (file3, null);
        return (null, _cts.IsCancellationRequested ? null : "The report didn't download.");
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        // The browser numbers the name ("… (3).xlsx") when the Downloads folder already has one; drop that.
        var name = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(e.ResultFilePath), @" \(\d+\)(?=\.xlsx$)", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return; // e.g. the PDF: leave it to the browser
        var target = Path.Combine(_saveFolder, name);
        try { if (File.Exists(target)) File.Delete(target); } catch (IOException) { /* Amazon's name gets a number added */ }
        e.ResultFilePath = target;
        e.Handled = true; // no save dialog
        _downloadStarted = true;
        Message.Text = "Downloading…";
        var op = e.DownloadOperation;
        op.StateChanged += (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed) _download?.TrySetResult(op.ResultFilePath);
            else if (op.State == CoreWebView2DownloadState.Interrupted) _download?.TrySetResult(null);
        };
    }

    /// <summary>Waits for the XLSX download; once one has started it gets as long as it needs (up to 2 minutes).</summary>
    private async Task<string?> WaitForDownloadAsync(int seconds)
    {
        var task = _download!.Task;
        var end = DateTime.UtcNow.AddSeconds(seconds);
        DateTime? started = null;
        while (!task.IsCompleted && !_cts.IsCancellationRequested)
        {
            if (_downloadStarted) started ??= DateTime.UtcNow;
            if (started is null ? DateTime.UtcNow > end : DateTime.UtcNow > started.Value.AddMinutes(2)) return null;
            await Delay(250);
        }
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    private async Task NavigateAsync(string url)
    {
        var core = Web.CoreWebView2;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
        core.NavigationCompleted += Handler;
        try
        {
            core.Navigate(url);
            await Task.WhenAny(done.Task, Task.Delay(60_000, _cts.Token).ContinueWith(_ => { }));
            await Delay(1500); // let the page's scripts set up the drop-downs
        }
        finally { core.NavigationCompleted -= Handler; }
    }

    private async Task<JsonElement> EvalAsync(string script)
    {
        try
        {
            var json = await Web.CoreWebView2.ExecuteScriptAsync(script);
            return JsonDocument.Parse(json).RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or COMException or InvalidOperationException)
        {
            return default;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private async Task Delay(int ms)
    {
        try { await Task.Delay(ms, _cts.Token); } catch (TaskCanceledException) { }
    }

    private async Task SaveDiagnosticsAsync()
    {
        try
        {
            var json = await Web.CoreWebView2.ExecuteScriptAsync(AmazonPage.AccountDiagnoseScript);
            Directory.CreateDirectory(_troubleFolder);
            File.WriteAllText(Path.Combine(_troubleFolder, $"account-page_{DateTime.Now:yyyy-MM-dd_HHmmss}.json"), json);
        }
        catch (Exception ex) when (ex is IOException or COMException or InvalidOperationException) { }
    }

    private void BringIntoView(string message)
    {
        Message.Text = message;
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        ShowInTaskbar = true;
        Activate();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts.Cancel();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_finished) { _cts.Cancel(); e.Cancel = true; } // RunAsync closes it once the work has stopped
        base.OnClosing(e);
    }
}
