using System.Globalization;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using RollingVineStats.Core;

namespace RollingVineStats.App;

public partial class MainWindow : Window
{
    private readonly Database _db;

    public MainWindow(Database db)
    {
        _db = db;
        InitializeComponent();
        Dashboard.Init(db, RefreshAll);
        Items.Init(db, RefreshAll);
        SettingsPage.Init(db, RefreshAll, _updater?.CurrentVersion);
        RefreshAll();
        TopNav.SelectedIndex = 0;
        ApplyBackground();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        // Windows and the 14-day warning count from today, so recalculate when the date changes (also after sleep).
        var shownDay = DateTime.Today;
        var dayTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        dayTimer.Tick += (_, _) => { if (DateTime.Today != shownDay) { shownDay = DateTime.Today; RefreshAll(); } };
        dayTimer.Start();
        Closed += (_, _) => dayTimer.Stop();

        // Automatic report download: shortly after start-up, then checked every 15 minutes while the app is open.
        _autoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _autoTimer.Tick += async (_, _) => await FetchIfDueAsync();
        Loaded += async (_, _) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            await FetchIfDueAsync();
            _autoTimer.Start();
        };

        // Installed copies look for a new version shortly after start-up and then every 6 hours.
        if (_updater is not null)
        {
            ShowWhatsNewAfterUpdate(_updater.CurrentVersion, AppUpdater.RepositoryUrl);
            var updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(6) };
            updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
            Loaded += async (_, _) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                await CheckForUpdateAsync();
                updateTimer.Start();
            };
            // A downloaded update the user didn't restart for is installed after the app closes.
            Closed += (_, _) => { if (!_restarting) _updater.ApplyOnExit(); };
        }
    }

    private readonly AppUpdater? _updater = AppUpdater.Create();
    private bool _restarting;

    private async Task CheckForUpdateAsync()
    {
        if (_updater is null || _updater.ReadyVersion is not null) return;
        if (await _updater.CheckAndDownloadAsync() is { } version)
        {
            UpdateText.Text = $"Version {version} is ready. It installs the next time you close the app, or restart now.";
            UpdatePanel.Visibility = Visibility.Visible;
            WhatsNewPanel.Visibility = Visibility.Collapsed; // the newer notice takes its place
        }
    }

    private const string LastOpenedVersionKey = "last_opened_version";
    private string? _changelogUrl;

    /// <summary>
    /// The first time the app opens after an update, offers a link to the changelog on GitHub. The version is
    /// recorded straight away, so the notice isn't shown again whether or not the link is clicked.
    /// </summary>
    private void ShowWhatsNewAfterUpdate(string? version, string? repositoryUrl)
    {
        if (version is null) return;
        var updated = UpdateNotice.IsFirstOpenAfterUpdate(_db.GetValue(LastOpenedVersionKey), version, _db.CountOrderRows() > 0);
        _db.SetValue(LastOpenedVersionKey, version);
        if (!updated || repositoryUrl is null) return;
        _changelogUrl = UpdateNotice.ChangelogUrl(repositoryUrl, version);
        WhatsNewText.Text = $"Updated to version {version}.";
        WhatsNewPanel.Visibility = Visibility.Visible;
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e)
    {
        WhatsNewPanel.Visibility = Visibility.Collapsed;
        if (_changelogUrl is not null)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_changelogUrl) { UseShellExecute = true });
    }

    private void RestartToUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updater is null) return;
        if (_fetching)
        {
            MessageBox.Show(this, "The Amazon report is still downloading. Try again when it's finished.", "Update",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!Items.ConfirmLeave()) return;
        // Close the other windows first so a review being written gets its chance to be saved.
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList()) w.Close();
        if (Application.Current.Windows.OfType<Window>().Any(w => w != this && w.IsVisible)) return;
        _restarting = true;
        _updater.ApplyAndRestart();
    }

    private readonly System.Windows.Threading.DispatcherTimer _autoTimer;
    private bool _fetching;
    private bool _autoPaused; // set when an automatic download fails; cleared by restarting the app
    private const string LastCheckKey = "amazon_report_last_check";

    private async Task FetchIfDueAsync()
    {
        var hours = _db.LoadSettings().AutoReportHours;
        if (hours <= 0 || _fetching || _autoPaused) return;
        var last = _db.GetValue(LastCheckKey) is { } v && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
            ? t : DateTime.MinValue;
        if (DateTime.UtcNow - last < TimeSpan.FromHours(hours)) return;
        await FetchAsync(automatic: true);
    }

    private async void FetchAmazon_Click(object sender, RoutedEventArgs e) => await FetchAsync(automatic: false);

    /// <summary>Downloads this year's report (and last year's during January, to catch late changes) and imports it.</summary>
    private async Task FetchAsync(bool automatic)
    {
        if (_fetching) return;
        _fetching = true;
        FetchButton.IsEnabled = false;
        FetchStatus.Text = "Getting the report from Amazon…";
        try
        {
            var today = DateTime.Today;
            var years = today.Month == 1 ? new[] { today.Year - 1, today.Year } : new[] { today.Year };
            var firstImport = _db.CountOrderRows() == 0;
            var outcome = await AmazonReportWindow.RunAsync(_db.Paths.DataFolder, years);

            if (outcome.Cancelled && outcome.Files.Count == 0)
            {
                if (automatic) _autoPaused = true;
                FetchStatus.Text = "Cancelled." + (automatic ? PausedNote : "");
                return;
            }
            int added = 0, updated = 0;
            var problems = new List<string>();
            if (outcome.Problem is not null) problems.Add(outcome.Problem);
            foreach (var file in outcome.Files)
            {
                try
                {
                    var r = ImportFile(file, backup: !automatic);
                    added += r.Added; updated += r.Updated;
                }
                catch (Exception ex) when (ex is ImportException or System.IO.IOException)
                {
                    problems.Add($"{System.IO.Path.GetFileName(file)}: {ex.Message}");
                }
            }
            var failed = outcome.Files.Count == 0 || problems.Count > 0;
            if (outcome.Files.Count > 0 && problems.Count == 0)
            {
                // Only a successful check counts, so a failure is retried the next time the app starts.
                _db.SetValue(LastCheckKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                _autoPaused = false;
            }
            if (failed && automatic) _autoPaused = true;

            FetchStatus.Text = outcome.Files.Count == 0
                ? "Couldn't get the report: " + (problems.FirstOrDefault() ?? "unknown problem")
                : $"Checked Amazon {DateTime.Now:h:mm tt}: " +
                  (added + updated == 0 ? "nothing new." : $"{added} new, {updated} updated.") +
                  (problems.Count > 0 ? " " + string.Join(" ", problems) : "");
            if (failed)
            {
                if (automatic) FetchStatus.Text += PausedNote;
                MessageBox.Show(this, FetchStatus.Text, "Amazon report", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            RefreshAll();
            if (firstImport && added > 0) ShowFirstImportTip();
        }
        catch (Exception ex)
        {
            if (automatic) _autoPaused = true;
            FetchStatus.Text = "Couldn't get the report: " + ex.Message + (automatic ? PausedNote : "");
            MessageBox.Show(this, FetchStatus.Text, "Amazon report", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _fetching = false;
            FetchButton.IsEnabled = true;
        }
    }

    private const string PausedNote =
        "\nAutomatic downloads are paused until the app is restarted; \"Get report from Amazon\" still works.";

    private ImportResult ImportFile(string path, bool backup)
    {
        var (rows, warnings) = AmazonReportReader.Read(path);
        if (backup) _db.Backup("before-import", _db.LoadSettings().BackupsToKeep);
        return _db.UpsertOrders(rows, warnings);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(ApplyBackground);
    }

    /// <summary>The blue-grey background, in a darker version when Windows apps use dark mode.</summary>
    private void ApplyBackground()
    {
        var dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                                     "AppsUseLightTheme", 1) is 0;
        static System.Windows.Media.Color C(string hex) => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var (start, middle, end) = dark ? ("#1A2433", "#20262F", "#262728") : ("#D2DDEA", "#E2E7EE", "#F2F3F4");
        Resources["PaneBackground"] = new System.Windows.Media.SolidColorBrush(C(start));
        Resources["PageBackground"] = new System.Windows.Media.LinearGradientBrush(
            new System.Windows.Media.GradientStopCollection
            {
                new(C(start), 0), new(C(middle), 0.55), new(C(end), 1),
            }, new Point(0, 0), new Point(1, 0));
    }

    private bool _navigating;

    /// <summary>The navigation pane is two lists (top and bottom); picking in one clears the other.</summary>
    private void Nav_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_navigating || sender is not System.Windows.Controls.ListBox list
            || list.SelectedItem is not System.Windows.Controls.ListBoxItem item) return;
        var page = int.Parse((string)item.Tag);
        var other = list == TopNav ? BottomNav : TopNav;
        if (page == Tabs.SelectedIndex && other.SelectedItem is null && e.RemovedItems.Count > 0) return;
        _navigating = true;
        other.SelectedItem = null;
        _navigating = false;
        // Leaving the Items page with unsaved edits asks first.
        if (Tabs.SelectedIndex == 1 && page != 1 && !Items.ConfirmLeave())
        {
            _navigating = true;
            list.SelectedItem = null;
            TopNav.SelectedIndex = 1;
            _navigating = false;
            return;
        }
        Tabs.SelectedIndex = page;
        PageTitle.Text = ((System.Windows.Controls.TabItem)Tabs.Items[page]).Header.ToString();
    }

    /// <summary>Called whenever data or settings change so every tab shows current numbers.</summary>
    private void RefreshAll()
    {
        var last = _db.LastImported();
        LastImportText.Text = last is null
            ? "No report imported yet"
            : $"Last imported {last:MM/dd/yyyy h:mm tt}";
        Dashboard.Refresh();
        Items.Refresh();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!Items.ConfirmLeave()) e.Cancel = true;
        base.OnClosing(e);
    }

    private void ImportAmazon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the Amazon Vine itemized report",
            Filter = "Excel workbook (*.xlsx)|*.xlsx",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
        };
        if (dlg.ShowDialog(this) != true) return;
        var firstImport = _db.CountOrderRows() == 0;
        ImportResult? imported = null;
        try
        {
            var result = imported = ImportFile(dlg.FileName, backup: true);
            var msg = new StringBuilder("Import finished: " + result);
            if (result.Warnings.Count > 0)
            {
                msg.AppendLine().AppendLine().AppendLine("Notes:");
                foreach (var w in result.Warnings.Take(15)) msg.AppendLine("• " + w);
                if (result.Warnings.Count > 15) msg.AppendLine($"…and {result.Warnings.Count - 15} more.");
            }
            MessageBox.Show(this, msg.ToString(), "Import", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (ImportException ex)
        {
            MessageBox.Show(this, ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (System.IO.IOException ex)
        {
            MessageBox.Show(this, "The file could not be read:\n\n" + ex.Message, "Import", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshAll();
        if (firstImport && imported is { Added: > 0 }) ShowFirstImportTip();
    }

    private const string FirstImportTipKey = "first_import_tip_shown";

    /// <summary>
    /// Shown once, after the first report is imported: Amazon's report doesn't say which items were reviewed,
    /// so everything starts out as not reviewed.
    /// </summary>
    private void ShowFirstImportTip()
    {
        if (_db.GetValue(FirstImportTipKey) is not null) return;
        _db.SetValue(FirstImportTipKey, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        const string tip =
            "Your Vine orders are in. One thing to do before the numbers are right:\n\n" +
            "Amazon's report doesn't say which items you've already reviewed, so every item starts out as not reviewed.\n\n" +
            "To mark the ones you've reviewed:\n" +
            "  1. Open Items & Reviews.\n" +
            "  2. Select the reviewed items. Hold Ctrl to pick several, or Shift to pick a range. " +
            "The \"Not reviewed\" filter at the top helps.\n" +
            "  3. Click \"Mark selected as reviewed\".\n\n" +
            "From now on you don't need to do this for reviews you write with \"Write a review…\": " +
            "\"Save & fill Amazon form\" marks the item as reviewed automatically. \"Save only\" keeps a draft, which doesn't count yet.\n\n" +
            "Open Items & Reviews now?";
        if (MessageBox.Show(this, tip, "Welcome to Rolling Vine Stats", MessageBoxButton.YesNo, MessageBoxImage.Information)
            == MessageBoxResult.Yes)
            TopNav.SelectedIndex = 1;
    }

    private void WriteReview_Click(object sender, RoutedEventArgs e) => ReviewWindow.Open(_db, RefreshAll, null);
}
