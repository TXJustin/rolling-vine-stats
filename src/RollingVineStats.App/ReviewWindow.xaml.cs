using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using RollingVineStats.Core;

namespace RollingVineStats.App;

/// <summary>
/// Amazon's review page in a built-in browser, with a review form beside it. Replaces the Text Blaze snippet:
/// "Save &amp; fill" stores the review locally and fills Amazon's form; the user adds media and submits on Amazon.
/// </summary>
public partial class ReviewWindow : Window
{
    private static ReviewWindow? _instance;

    private readonly Database _db;
    private readonly Action _changed;
    private string? _pendingUrl;      // requested before the browser finished starting
    private ReviewTarget? _target;    // the item the form is for
    private string? _pageProductName; // product name read from Amazon's page
    private bool _loading;
    private bool _dirty;

    /// <summary>Opens (or brings forward) the review window, on the review page for <paramref name="asin"/> or the Vine reviews page.</summary>
    public static void Open(Database db, Action changed, string? asin)
    {
        if (_instance is null)
        {
            _instance = new ReviewWindow(db, changed);
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
        _instance.Navigate(asin is null ? AmazonPage.VineReviewsUrl : AmazonPage.ReviewUrl(asin));
    }

    private ReviewWindow(Database db, Action changed)
    {
        _db = db;
        _changed = changed;
        InitializeComponent();
        Stars.ValueChanged += (_, _) => MarkDirty();
        Loaded += async (_, _) => await StartBrowserAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Fill_Click(this, e); }
        };
        ShowTarget(null);
    }

    // ------------------------------------------------------------ browser

    private async Task StartBrowserAsync()
    {
        try
        {
            // Browser profile (Amazon sign-in, cookies) lives in local app data, not the synced Documents folder.
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Rolling Vine Stats", "Browser");
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException)
        {
            BrowserMessage.Text = "The built-in browser could not start. It needs the Microsoft Edge WebView2 Runtime, " +
                                  "which is part of Windows 11 (download it from Microsoft if it was removed).\n\n" + ex.Message;
            BrowserMessage.Visibility = Visibility.Visible;
            return;
        }

        var core = Web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = true;
        core.SourceChanged += (_, _) => OnUrlChanged(core.Source);
        core.HistoryChanged += (_, _) => { BackButton.IsEnabled = core.CanGoBack; ForwardButton.IsEnabled = core.CanGoForward; };
        core.NavigationCompleted += async (_, _) => await ReadProductNameAsync();
        // Keep links that would open a new window inside this one.
        core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); };

        Navigate(_pendingUrl ?? AmazonPage.VineReviewsUrl);
        _pendingUrl = null;
    }

    private void Navigate(string url)
    {
        if (Web.CoreWebView2 is null) { _pendingUrl = url; return; }
        Web.CoreWebView2.Navigate(url);
    }

    private void OnUrlChanged(string url)
    {
        AddressBox.Text = url;
        var asin = AmazonPage.ReviewAsin(url);
        if (asin is null || asin == _target?.Asin) return;
        if (_dirty && _target is not null)
        {
            var answer = MessageBox.Show(this, $"Save your unsaved review of \"{Short(ProductName())}\" before switching to the new item?",
                "Rolling Vine Stats", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) SaveCurrent();
        }
        _pageProductName = null;
        ShowTarget(_db.FindReviewTarget(asin));
    }

    private async Task ReadProductNameAsync()
    {
        if (_target is null || Web.CoreWebView2 is null || AmazonPage.ReviewAsin(Web.CoreWebView2.Source) != _target.Asin) return;
        // The review form may render a moment after the page loads, so try a few times.
        for (var attempt = 0; attempt < 6 && _pageProductName is null; attempt++)
        {
            try
            {
                using var doc = JsonDocument.Parse(await Web.CoreWebView2.ExecuteScriptAsync(AmazonPage.ReadProductScript));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.GetProperty("productName").GetString() is { Length: > 0 } name)
                    _pageProductName = name;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or COMException) { }
            if (_pageProductName is null) await Task.Delay(700);
        }
        if (_target?.Item is null && _pageProductName is not null) ProductText.Text = _pageProductName;
    }

    private void Back_Click(object sender, RoutedEventArgs e) { if (Web.CoreWebView2?.CanGoBack == true) Web.CoreWebView2.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (Web.CoreWebView2?.CanGoForward == true) Web.CoreWebView2.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => Web.CoreWebView2?.Reload();
    private void VineHome_Click(object sender, RoutedEventArgs e) => Navigate(AmazonPage.VineReviewsUrl);

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = AddressBox.Text.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)) Navigate(uri.ToString());
    }

    // ------------------------------------------------------------ form

    private void ShowTarget(ReviewTarget? target)
    {
        _target = target;
        _loading = true;
        var existing = target?.Existing;
        Stars.Value = existing?.Stars;
        TitleBox.Text = existing?.Title ?? "";
        BodyBox.Text = existing?.Body ?? "";
        _loading = false;
        _dirty = false;

        var enabled = target is not null;
        FillButton.IsEnabled = SaveButton.IsEnabled = Stars.IsEnabled = TitleBox.IsEnabled = BodyBox.IsEnabled = enabled;
        StatusText.Text = "";
        if (target is null)
        {
            ProductText.Text = "Open an item's review page on Amazon to start.";
            MatchText.Text = "Use \"Vine reviews\" above, or the \"Write review\" button on the Items & Reviews tab.";
        }
        else
        {
            ProductText.Text = ProductName();
            ProductText.ToolTip = ProductText.Text;
            MatchText.Text = (target.Item, existing) switch
            {
                ({ } i, { Body.Length: > 0 } r) =>
                    $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin}. You saved a review{(r.ReviewDate is { } d ? $" on {d:MM/dd/yyyy}" : "")}; it's loaded below so you can rework it.",
                ({ } i, not null) => $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin}. Marked as reviewed earlier, with no saved text.",
                ({ } i, null) => $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin} · {i.EstimatedTaxValue:C} ETV",
                (null, not null) => $"{target.Asin} isn't in your imported Amazon reports yet. Your saved review is loaded; it will be matched to the order after your next import.",
                (null, null) => $"{target.Asin} isn't in your imported Amazon reports yet. That's normal for new items: the review is saved now and matched to its order after your next import.",
            };
        }
        UpdateCounts();
    }

    private string ProductName()
    {
        if (_target is null) return "";
        if (_target.Item is not null) return _target.Item.ProductName;
        if (_pageProductName is not null) return _pageProductName;
        return string.IsNullOrEmpty(_target.Existing?.ProductName) ? $"Item {_target.Asin}" : _target.Existing.ProductName;
    }

    private void Field_Changed(object sender, RoutedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        TitleCount.Text = $"{TitleBox.Text.Length} characters";
        var words = BodyBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        BodyCount.Text = $"{words} words · {BodyBox.Text.Length} characters";
    }

    private void SaveCurrent()
    {
        if (_target is null) return;
        _db.SaveReview(new Review
        {
            OrderNumber = _target.Item?.OrderNumber,
            Asin = _target.Asin,
            ProductName = _target.Item?.ProductName ?? _pageProductName ?? _target.Existing?.ProductName ?? "",
            ReviewDate = DateOnly.FromDateTime(DateTime.Today),
            Stars = Stars.Value,
            Title = TitleBox.Text.Trim(),
            Body = BodyBox.Text.Trim(),
            Source = "app",
        });
        _dirty = false;
        _target = _db.FindReviewTarget(_target.Asin);
        _changed();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_target is null) return;
        SaveCurrent();
        StatusText.Text = "Saved. Nothing was filled in on Amazon.";
    }

    private async void Fill_Click(object sender, RoutedEventArgs e)
    {
        if (_target is null || !FillButton.IsEnabled) return;
        var core = Web.CoreWebView2;
        if (core is null || AmazonPage.ReviewAsin(core.Source) != _target.Asin)
        {
            StatusText.Text = "The browser isn't showing this item's review page any more. Go back to it, then try again.";
            return;
        }
        var missing = new List<string>();
        if (Stars.Value is null) missing.Add("a star rating");
        if (TitleBox.Text.Trim().Length == 0) missing.Add("a title");
        if (BodyBox.Text.Trim().Length == 0) missing.Add("review text");
        if (missing.Count > 0 &&
            MessageBox.Show(this, $"This review has no {string.Join(" or ", missing)}. Save and fill anyway?", "Rolling Vine Stats",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        SaveCurrent();
        FillButton.IsEnabled = false;
        try
        {
            var json = await core.ExecuteScriptAsync(AmazonPage.FillScript(Stars.Value, TitleBox.Text.Trim(), BodyBox.Text.Trim()));
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) throw new JsonException("no result");
            var notes = r.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).ToList();
            StatusText.Text = notes.Count == 0
                ? "Saved and filled in. Add any photos or videos on Amazon's page, check it over, then click Submit there."
                : "Saved, but part of Amazon's form couldn't be filled: " + string.Join(" ", notes) +
                  " Use Copy to paste it in yourself, and please save the page details (link below) so this can be fixed.";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or COMException)
        {
            StatusText.Text = "Saved, but Amazon's form couldn't be filled in (" + ex.Message + "). Use Copy to paste it in yourself.";
        }
        finally
        {
            FillButton.IsEnabled = true;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        var text = title.Length == 0 ? BodyBox.Text : title + "\r\n\r\n" + BodyBox.Text;
        if (text.Trim().Length == 0) return;
        Clipboard.SetText(text);
        StatusText.Text = "Copied to the clipboard.";
    }

    private async void Diagnose_Click(object sender, RoutedEventArgs e)
    {
        if (Web.CoreWebView2 is null) return;
        try
        {
            var json = await Web.CoreWebView2.ExecuteScriptAsync(AmazonPage.DiagnoseScript);
            using var doc = JsonDocument.Parse(json);
            var folder = Path.Combine(_db.Paths.DataFolder, "Troubleshooting");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"amazon-page-details_{DateTime.Now:yyyy-MM-dd_HHmmss}.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }));
            StatusText.Text = "Page details saved to " + file + ". It lists the form's fields and labels, not anything you typed.";
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or COMException)
        {
            StatusText.Text = "Couldn't save the page details: " + ex.Message;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_dirty && _target is not null)
        {
            var answer = MessageBox.Show(this, $"Save your review of \"{Short(ProductName())}\" before closing?", "Rolling Vine Stats",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer == MessageBoxResult.Yes) SaveCurrent();
        }
        base.OnClosing(e);
    }

    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "…";
}
