using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using RollingVineStats.Core;

namespace RollingVineStats.App;

/// <summary>
/// A small browser for writing Vine reviews, replacing the Text Blaze snippet. The first tab is the Vine reviews
/// list; each item opened from it gets a closable Review tab and Product tab. The form on the right belongs to the
/// item whose tab is showing, and each item keeps its own unsaved text. "Save &amp; fill" stores the review locally
/// and fills Amazon's form; the user adds media and submits on Amazon.
/// </summary>
public partial class ReviewWindow : Window
{
    private enum Kind { Vine, Review, Product }

    /// <summary>One item being reviewed: its tabs, browsers and form contents.</summary>
    private sealed class ItemSession(string asin)
    {
        public string Asin { get; } = asin;
        public ReviewTarget Target { get; set; } = null!;
        public TabItem ReviewTab { get; set; } = null!;
        public WebView2 ReviewWeb { get; set; } = null!;
        public TabItem? ProductTab { get; set; }
        public WebView2? ProductWeb { get; set; }
        public string? PageProductName { get; set; }
        public int? Stars { get; set; }
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public bool Dirty { get; set; }
        public string Status { get; set; } = "";
        public bool FillFailed { get; set; }
        /// <summary>Photos and videos chosen in the form this time (original paths).</summary>
        public List<string> Media { get; } = [];
        /// <summary>Of those, the ones already given to Amazon's form, so filling again doesn't upload them twice.</summary>
        public HashSet<string> Attached { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Of those, the ones already copied into the data folder.</summary>
        public HashSet<string> Copied { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static ReviewWindow? _instance;

    private readonly Database _db;
    private readonly Action _changed;
    private readonly List<ItemSession> _sessions = [];
    private readonly Dictionary<TabItem, WebView2> _tabWeb = [];
    private readonly Dictionary<WebView2, Task> _ready = [];
    private CoreWebView2Environment? _env;
    private string? _pendingUrl;      // requested before the browser finished starting
    private ItemSession? _active;      // item whose form is showing
    private bool _loading;

    /// <summary>Opens (or brings forward) the review window: on <paramref name="asin"/>'s review page, or the Vine reviews list.</summary>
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
        if (asin is null) _instance.BrowserTabs.SelectedItem = _instance.VineTab;
        else _instance.Route(AmazonPage.ReviewUrl(asin), null);
    }

    private ReviewWindow(Database db, Action changed)
    {
        _db = db;
        _changed = changed;
        InitializeComponent();
        _tabWeb[VineTab] = VineWeb;
        SpellingMenu.Attach(db.Paths.DataFolder, TitleBox, BodyBox);
        Stars.ValueChanged += (_, _) => MarkDirty();
        Loaded += async (_, _) => await StartBrowserAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; Fill_Click(this, e); }
            if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; CloseTab(BrowserTabs.SelectedItem as TabItem); }
        };
        ShowForm(null);
    }

    // ------------------------------------------------------------ browsers and tabs

    private WebView2 CurrentWeb => BrowserTabs.SelectedItem is TabItem t && _tabWeb.TryGetValue(t, out var w) ? w : VineWeb;

    private async Task StartBrowserAsync()
    {
        try
        {
            // All tabs (and the report download) share one browser profile, so one sign-in covers everything.
            _env = await BrowserProfile.EnvironmentAsync();
            var ready = InitWebAsync(VineWeb, Kind.Vine, null);
            _ready[VineWeb] = ready;
            await ready;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException)
        {
            BrowserMessage.Text = "The built-in browser could not start. It needs the Microsoft Edge WebView2 Runtime, " +
                                  "which is part of Windows 11 (download it from Microsoft if it was removed).\n\n" + ex.Message;
            BrowserMessage.Visibility = Visibility.Visible;
            BrowserTabs.Visibility = VineWeb.Visibility = Visibility.Collapsed;
            return;
        }
        VineWeb.CoreWebView2.Navigate(AmazonPage.VineReviewsUrl);
        if (_pendingUrl is { } url) { _pendingUrl = null; Route(url, null); }
    }

    private async Task InitWebAsync(WebView2 web, Kind kind, ItemSession? s)
    {
        await web.EnsureCoreWebView2Async(_env);
        var core = web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = true;
        core.SourceChanged += (_, _) => { if (web == CurrentWeb) ShowNavigation(); };
        core.HistoryChanged += (_, _) => { if (web == CurrentWeb) ShowNavigation(); };
        // Amazon opens review buttons and product links in new windows: send each to the right tab.
        core.NewWindowRequested += (_, e) => { e.Handled = true; Route(e.Uri, web); };
        core.NavigationStarting += (_, e) =>
        {
            if (!Belongs(kind, s, e.Uri)) { e.Cancel = true; Route(e.Uri, web); }
        };
        if (kind == Kind.Review && s is not null)
        {
            core.NavigationCompleted += async (_, _) => await ReadProductNameAsync(s);
        }
    }

    /// <summary>Whether a page may load in a tab of this kind, or should go to another tab.</summary>
    private static bool Belongs(Kind kind, ItemSession? s, string url)
    {
        var review = AmazonPage.ReviewAsin(url);
        var product = review is null ? AmazonPage.ProductAsin(url) : null;
        return kind switch
        {
            Kind.Vine => review is null && product is null,        // items open in their own tabs
            Kind.Review => (review is null || review == s?.Asin) && product is null,
            _ => review is null,                                     // product tab: browse freely, but not into reviews
        };
    }

    private void Navigate(WebView2 web, string url)
    {
        if (web.CoreWebView2 is not null) { web.CoreWebView2.Navigate(url); return; }
        if (_ready.TryGetValue(web, out var ready))
            ready.ContinueWith(_ => web.CoreWebView2?.Navigate(url), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Opens a link in the tab it belongs in, creating the item's tabs if needed.</summary>
    private void Route(string url, WebView2? from)
    {
        if (_env is null) { _pendingUrl = url; return; }
        if (AmazonPage.ReviewAsin(url) is { } reviewAsin)
        {
            var isNew = !_sessions.Any(x => x.Asin == reviewAsin);
            var s = Session(reviewAsin, reviewUrl: url);
            if (!isNew && AmazonPage.ReviewAsin(s.ReviewWeb.CoreWebView2?.Source) != reviewAsin) Navigate(s.ReviewWeb, url);
            BrowserTabs.SelectedItem = s.ReviewTab;
        }
        else if (AmazonPage.ProductAsin(url) is { } productAsin)
        {
            var s = _sessions.FirstOrDefault(x => x.Asin == productAsin);
            if (s is null) s = Session(productAsin, productUrl: url);
            else if (s.ProductWeb is null) ProductBrowser(s, url);
            else if (s.ProductWeb.CoreWebView2?.Source != url) Navigate(s.ProductWeb, url);
            // From the Vine list, a product click opens the same tabs as "Review item" and, like it, shows the review.
            BrowserTabs.SelectedItem = from == VineWeb ? s.ReviewTab : s.ProductTab;
        }
        else
        {
            Navigate(from ?? CurrentWeb, url);
        }
    }

    /// <summary>The item's session, creating its Review and Product tabs if it isn't open yet.</summary>
    private ItemSession Session(string asin, string? reviewUrl = null, string? productUrl = null)
    {
        var s = _sessions.FirstOrDefault(x => x.Asin == asin);
        if (s is not null) return s;

        s = new ItemSession(asin) { Target = _db.FindReviewTarget(asin) };
        s.Stars = s.Target.Existing?.Stars;
        s.Title = s.Target.Existing?.Title ?? "";
        s.Body = s.Target.Existing?.Body ?? "";
        _sessions.Add(s);

        var session = s;
        s.ReviewWeb = NewBrowser(Kind.Review, s);
        s.ReviewTab = NewTab(s.ReviewWeb, () => CloseItem(session, cancel: false), insertAfter: LastTab());
        Navigate(s.ReviewWeb, reviewUrl ?? AmazonPage.ReviewUrl(asin));
        ProductBrowser(s, productUrl ?? AmazonPage.ProductUrl(asin));
        UpdateTabHeaders(s);
        return s;
    }

    private WebView2 ProductBrowser(ItemSession s, string url)
    {
        if (s.ProductWeb is not null) return s.ProductWeb;
        s.ProductWeb = NewBrowser(Kind.Product, s);
        s.ProductTab = NewTab(s.ProductWeb, () => CloseProduct(s), insertAfter: s.ReviewTab);
        Navigate(s.ProductWeb, url);
        UpdateTabHeaders(s);
        return s.ProductWeb;
    }

    private WebView2 NewBrowser(Kind kind, ItemSession s)
    {
        var web = new WebView2 { Visibility = Visibility.Hidden };
        BrowserHost.Children.Insert(0, web);
        _ready[web] = InitWebAsync(web, kind, s);
        return web;
    }

    private TabItem LastTab() => (TabItem)BrowserTabs.Items[^1];

    private TabItem NewTab(WebView2 web, Action close, TabItem insertAfter)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis };
        var x = new Button
        {
            Content = "✕", FontSize = 10, Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(6, 0, 0, 0),
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "Close tab (Ctrl+W)",
            Focusable = false,
        };
        x.Click += (_, _) => close();
        var tab = new TabItem { Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, x } } };
        tab.PreviewMouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; close(); } };
        _tabWeb[tab] = web;
        BrowserTabs.Items.Insert(BrowserTabs.Items.IndexOf(insertAfter) + 1, tab);
        return tab;
    }

    private static void SetTabText(TabItem? tab, string text, string tooltip)
    {
        if (tab?.Header is StackPanel { Children: [TextBlock tb, ..] }) tb.Text = text;
        if (tab is not null) tab.ToolTip = tooltip;
    }

    private void UpdateTabHeaders(ItemSession s)
    {
        var name = ProductName(s);
        var shortName = name.Length <= 24 ? name : name[..22].TrimEnd() + "…";
        SetTabText(s.ReviewTab, "✎ " + shortName, "Review: " + name);
        SetTabText(s.ProductTab, shortName, "Product page: " + name);
    }

    private void BrowserTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != BrowserTabs || BrowserTabs.SelectedItem is not TabItem tab) return;
        foreach (var (t, web) in _tabWeb) web.Visibility = t == tab ? Visibility.Visible : Visibility.Hidden;
        ShowNavigation();
        var session = _sessions.FirstOrDefault(s => s.ReviewTab == tab || s.ProductTab == tab);
        if (session != _active)
        {
            StoreForm();
            ShowForm(session);
        }
    }

    /// <summary>Shows the current tab's address and back/forward state.</summary>
    private void ShowNavigation()
    {
        var core = CurrentWeb.CoreWebView2;
        AddressBox.Text = core?.Source ?? "";
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
    }

    private void CloseTab(TabItem? tab)
    {
        if (tab is null || tab == VineTab) return;
        var s = _sessions.FirstOrDefault(x => x.ReviewTab == tab || x.ProductTab == tab);
        if (s is null) return;
        if (tab == s.ProductTab) CloseProduct(s); else CloseItem(s, cancel: false);
    }

    private void RemoveTab(TabItem tab)
    {
        if (BrowserTabs.SelectedItem == tab)
        {
            var i = BrowserTabs.Items.IndexOf(tab);
            BrowserTabs.SelectedIndex = i > 0 ? i - 1 : 0;
        }
        BrowserTabs.Items.Remove(tab);
        if (_tabWeb.Remove(tab, out var web))
        {
            _ready.Remove(web);
            BrowserHost.Children.Remove(web);
            web.Dispose();
        }
    }

    private void CloseProduct(ItemSession s)
    {
        if (s.ProductTab is null) return;
        RemoveTab(s.ProductTab);
        s.ProductTab = null;
        s.ProductWeb = null;
    }

    /// <summary>Closes an item's tabs. Returns false if the user chose to keep it open.</summary>
    private bool CloseItem(ItemSession s, bool cancel)
    {
        if (s == _active) StoreForm();
        if (s.Dirty)
        {
            if (cancel)
            {
                if (Ask($"Discard your unsaved changes to the review of \"{Short(ProductName(s))}\"?", MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return false;
            }
            else
            {
                var answer = Ask($"Save your review of \"{Short(ProductName(s))}\" before closing it?", MessageBoxButton.YesNoCancel);
                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes) Save(s);
            }
        }
        if (s == _active) { _active = null; }
        CloseProduct(s);
        RemoveTab(s.ReviewTab);
        _sessions.Remove(s);
        // Show the form for whichever tab is selected now.
        ShowForm(_sessions.FirstOrDefault(x => x.ReviewTab == BrowserTabs.SelectedItem || x.ProductTab == BrowserTabs.SelectedItem));
        return true;
    }

    private async Task ReadProductNameAsync(ItemSession s)
    {
        var core = s.ReviewWeb.CoreWebView2;
        if (core is null || s.PageProductName is not null || AmazonPage.ReviewAsin(core.Source) != s.Asin) return;
        // The review form may render a moment after the page loads, so try a few times.
        for (var attempt = 0; attempt < 6 && s.PageProductName is null && s.ReviewWeb.CoreWebView2 is not null; attempt++)
        {
            try
            {
                using var doc = JsonDocument.Parse(await core.ExecuteScriptAsync(AmazonPage.ReadProductScript));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.GetProperty("productName").GetString() is { Length: > 0 } name)
                    s.PageProductName = name;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or COMException or ObjectDisposedException) { }
            if (s.PageProductName is null) await Task.Delay(700);
        }
        if (s.PageProductName is null || !_sessions.Contains(s)) return;
        UpdateTabHeaders(s);
        if (s == _active) ProductText.Text = ProductName(s);
    }

    private void Back_Click(object sender, RoutedEventArgs e) { if (CurrentWeb.CoreWebView2?.CanGoBack == true) CurrentWeb.CoreWebView2.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (CurrentWeb.CoreWebView2?.CanGoForward == true) CurrentWeb.CoreWebView2.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => CurrentWeb.CoreWebView2?.Reload();

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = AddressBox.Text.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)) Route(uri.ToString(), CurrentWeb);
    }

    private void ShowProduct_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        ProductBrowser(_active, AmazonPage.ProductUrl(_active.Asin));
        BrowserTabs.SelectedItem = _active.ProductTab;
    }

    // ------------------------------------------------------------ form

    /// <summary>Copies what's in the form into the active item (before switching items).</summary>
    private void StoreForm()
    {
        if (_active is null) return;
        _active.Stars = Stars.Value;
        _active.Title = TitleBox.Text;
        _active.Body = BodyBox.Text;
        _active.Status = StatusText.Text;
    }

    private void ShowForm(ItemSession? s)
    {
        _active = s;
        _loading = true;
        Stars.Value = s?.Stars;
        TitleBox.Text = s?.Title ?? "";
        BodyBox.Text = s?.Body ?? "";
        StatusText.Text = s?.Status ?? "";
        DiagnoseText.Visibility = s?.FillFailed == true ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;

        foreach (var c in new UIElement[] { FillButton, SaveButton, CopyButton, CancelButton, Stars, TitleBox, BodyBox, AddMediaButton })
            c.IsEnabled = s is not null;
        ShowMedia();
        ProductLinkText.Visibility = s is null ? Visibility.Collapsed : Visibility.Visible;
        if (s is null)
        {
            ProductText.Text = _sessions.Count == 0 ? "Pick an item to review" : "Pick a tab to work on";
            MatchText.Text = _sessions.Count == 0
                ? "Click an item's review button (or its product link) in the Vine Reviews list. It opens in its own tabs here."
                : "Your open items keep their text. Choose one of their tabs above to carry on.";
        }
        else
        {
            ProductText.Text = ProductName(s);
            ProductText.ToolTip = ProductText.Text;
            MatchText.Text = Describe(s.Target);
        }
        UpdateCounts();
    }

    private static string Describe(ReviewTarget target) => (target.Item, target.Existing) switch
    {
        ({ } i, { IsDraft: true }) =>
            $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin}. Your saved draft is loaded below. It doesn't count as reviewed yet.",
        ({ } i, { Body.Length: > 0 } r) =>
            $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin}. You saved a review{(r.ReviewDate is { } d ? $" on {d:MM/dd/yyyy}" : "")}; it's loaded below so you can rework it.",
        ({ } i, not null) => $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin}. Marked as reviewed earlier, with no saved text.",
        ({ } i, null) => $"Ordered {i.OrderDate:MM/dd/yyyy} · {target.Asin} · {i.EstimatedTaxValue:C} ETV",
        (null, not null) => $"{target.Asin} isn't in your imported Amazon reports yet. Your saved review is loaded; it will be matched to the order after your next import.",
        (null, null) => $"{target.Asin} isn't in your imported Amazon reports yet. That's normal for new items: the review is saved now and matched to its order after your next import.",
    };

    private static string ProductName(ItemSession s)
    {
        if (s.Target.Item is not null) return s.Target.Item.ProductName;
        if (s.PageProductName is not null) return s.PageProductName;
        return string.IsNullOrEmpty(s.Target.Existing?.ProductName) ? $"Item {s.Asin}" : s.Target.Existing.ProductName;
    }

    // ------------------------------------------------------------ photos and videos

    private void AddMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose photos or videos for your review",
            Multiselect = true,
            Filter = ReviewMedia.PickerFilter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
            if (!_active.Media.Contains(f, StringComparer.OrdinalIgnoreCase)) _active.Media.Add(f);
        MarkDirty();
        ShowMedia();
    }

    private void ShowMedia()
    {
        MediaChips.Children.Clear();
        SavedMediaText.Visibility = Visibility.Collapsed;
        if (_active is not { } s) return;
        foreach (var file in s.Media)
        {
            var attached = s.Attached.Contains(file);
            var chip = new DockPanel();
            if (!attached)
            {
                var remove = new Button
                {
                    Content = "✕", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0), FontSize = 11,
                    Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
                    ToolTip = "Remove", VerticalAlignment = VerticalAlignment.Center,
                };
                remove.Click += (_, _) => { s.Media.Remove(file); ShowMedia(); };
                DockPanel.SetDock(remove, Dock.Right);
                chip.Children.Add(remove);
            }
            chip.Children.Add(new TextBlock
            {
                Text = (ReviewMedia.IsPhoto(file) ? "🖼 " : "🎬 ") + Path.GetFileName(file) + (attached ? " · attached" : ""),
                VerticalAlignment = VerticalAlignment.Center, ToolTip = file,
                MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var border = new Border
            {
                Child = chip, CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, attached ? 8 : 2, 3),
                Margin = new Thickness(0, 4, 6, 0), BorderThickness = new Thickness(1),
            };
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlLightBrushKey);
            border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            MediaChips.Children.Add(border);
        }
        var saved = ReviewMedia.SavedFiles(_db.Paths.DataFolder, s.Asin);
        if (saved.Count > 0)
        {
            SavedMediaRun.Text = ReviewMedia.Describe(saved) + " saved ·";
            SavedMediaText.Visibility = Visibility.Visible;
        }
    }

    private void OpenMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        var folder = ReviewMedia.MediaFolder(_db.Paths.DataFolder, _active.Asin);
        if (Directory.Exists(folder))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    /// <summary>Copies the item's new photos and videos into the data folder (if that setting is on), in the background.</summary>
    private async Task SaveMediaCopiesAsync(ItemSession s)
    {
        if (!_db.LoadSettings().SaveReviewMedia) return;
        var pending = s.Media.Where(f => !s.Copied.Contains(f)).ToList();
        if (pending.Count == 0) return;
        var failed = await Task.Run(() => ReviewMedia.SaveCopies(_db.Paths.DataFolder, s.Asin, pending));
        foreach (var f in pending) s.Copied.Add(f);
        if (failed > 0)
        {
            s.Status += $" {failed} photo/video file{(failed == 1 ? "" : "s")} couldn't be copied into the app's data folder.";
            if (_active == s) StatusText.Text = s.Status;
        }
        if (_active == s) ShowMedia();
    }

    private void Field_Changed(object sender, RoutedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_loading || _active is null) return;
        _active.Dirty = true;
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        TitleCount.Text = $"{TitleBox.Text.Length} characters";
        var words = BodyBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        BodyCount.Text = $"{words} words · {BodyBox.Text.Length} characters";
    }

    /// <summary>
    /// Saves the review. Unless it's on its way to Amazon (<paramref name="submitting"/>) it's a draft, which doesn't
    /// count as reviewed. Saving changes to a review that already counts doesn't turn it back into a draft.
    /// </summary>
    private void Save(ItemSession s, bool submitting = false)
    {
        if (s == _active) StoreForm();
        // Looked up now, not when the tab opened: it may have been marked as submitted in Items & Reviews since.
        var order = s.Target.Item?.OrderNumber;
        var counted = _db.GetReviews().Any(r => r.OrderNumber == order && r.Asin == s.Asin && !r.IsDraft);
        _db.SaveReview(new Review
        {
            OrderNumber = s.Target.Item?.OrderNumber,
            Asin = s.Asin,
            ProductName = s.Target.Item?.ProductName ?? s.PageProductName ?? s.Target.Existing?.ProductName ?? "",
            ReviewDate = DateOnly.FromDateTime(DateTime.Today),
            Stars = s.Stars,
            Title = s.Title.Trim(),
            Body = s.Body.Trim(),
            Source = "app",
            IsDraft = !submitting && !counted,
        });
        s.Dirty = false;
        s.Target = _db.FindReviewTarget(s.Asin);
        _changed();
        _ = SaveMediaCopiesAsync(s);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_active is null) return;
        Save(_active);
        StatusText.Text = _active.Target.Existing is { IsDraft: true }
            ? "Saved as a draft. It doesn't count as reviewed yet, and nothing was filled in on Amazon."
            : "Saved. Nothing was filled in on Amazon.";
    }

    private async void Fill_Click(object sender, RoutedEventArgs e)
    {
        if (_active is not { } s || !FillButton.IsEnabled) return;
        var core = s.ReviewWeb.CoreWebView2;
        if (core is null || AmazonPage.ReviewAsin(core.Source) != s.Asin)
        {
            StatusText.Text = "This item's Review tab isn't showing its review page any more. Go back to it, then try again.";
            BrowserTabs.SelectedItem = s.ReviewTab;
            return;
        }
        var missing = new List<string>();
        if (Stars.Value is null) missing.Add("a star rating");
        if (TitleBox.Text.Trim().Length == 0) missing.Add("a title");
        if (BodyBox.Text.Trim().Length == 0) missing.Add("review text");
        if (missing.Count > 0 &&
            Ask($"This review has no {string.Join(" or ", missing)}. Save and fill anyway?", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        Save(s, submitting: true);
        BrowserTabs.SelectedItem = s.ReviewTab;
        FillButton.IsEnabled = false;
        string status;
        var failed = true;
        try
        {
            var json = await core.ExecuteScriptAsync(AmazonPage.FillScript(s.Stars, s.Title.Trim(), s.Body.Trim()));
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) throw new JsonException("no result");
            var notes = r.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).ToList();
            failed = notes.Count > 0;
            status = notes.Count == 0
                ? "Saved and filled in."
                : "Saved, but part of Amazon's form couldn't be filled: " + string.Join(" ", notes) +
                  " Use Copy to paste it in yourself.";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or COMException)
        {
            status = "Saved, but Amazon's form couldn't be filled in (" + ex.Message + "). Use Copy to paste it in yourself.";
        }

        // Photos and videos not yet given to this page
        var pending = s.Media.Where(f => !s.Attached.Contains(f)).ToList();
        if (pending.Count > 0)
        {
            var result = await ReviewMedia.AttachToPageAsync(core, pending);
            foreach (var f in result.Attached) s.Attached.Add(f);
            if (result.Attached.Count > 0) status += $" Attached {ReviewMedia.Describe(result.Attached)}.";
            if (result.NotAttached.Count > 0)
                status += $" Couldn't find Amazon's upload for {ReviewMedia.Describe(result.NotAttached)} " +
                          $"({string.Join(", ", result.NotAttached.Select(Path.GetFileName))}): add them with the upload button on Amazon's page.";
        }
        StatusText.Text = status + " Check it over, then click Submit there. Cancel closes this item's tabs when you're done.";
        if (failed) StatusText.Text += " To help get this fixed, save the page details (link below).";
        s.Status = StatusText.Text;
        s.FillFailed = failed;
        DiagnoseText.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        ShowMedia();
        FillButton.IsEnabled = _active is not null;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        var text = title.Length == 0 ? BodyBox.Text : title + "\r\n\r\n" + BodyBox.Text;
        if (text.Trim().Length == 0) return;
        Clipboard.SetText(text);
        StatusText.Text = "Copied to the clipboard.";
    }

    /// <summary>Closes the current item's tabs and returns to a refreshed Vine Reviews list.</summary>
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_active is not { } s || !CloseItem(s, cancel: true)) return;
        BrowserTabs.SelectedItem = VineTab;
        VineWeb.CoreWebView2?.Reload();
    }

    private async void Diagnose_Click(object sender, RoutedEventArgs e)
    {
        if (_active?.ReviewWeb.CoreWebView2 is not { } core)
        {
            StatusText.Text = "Open the item's Review tab first, then save the page details.";
            return;
        }
        try
        {
            var json = await core.ExecuteScriptAsync(AmazonPage.DiagnoseScript);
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
        StoreForm();
        var unsaved = _sessions.Where(s => s.Dirty).ToList();
        if (unsaved.Count > 0)
        {
            var what = unsaved.Count == 1 ? $"your review of \"{Short(ProductName(unsaved[0]))}\"" : $"your {unsaved.Count} unsaved reviews";
            var answer = Ask($"Save {what} before closing?", MessageBoxButton.YesNoCancel);
            if (answer == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (answer == MessageBoxResult.Yes) foreach (var s in unsaved) Save(s);
        }
        base.OnClosing(e);
    }

    private MessageBoxResult Ask(string text, MessageBoxButton buttons, MessageBoxImage icon = MessageBoxImage.Question) =>
        MessageBox.Show(this, text, "Rolling Vine Stats", buttons, icon);

    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "…";
}
