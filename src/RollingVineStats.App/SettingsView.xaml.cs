using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RollingVineStats.Core;

namespace RollingVineStats.App;

public partial class SettingsView : UserControl
{
    private Database _db = null!;
    private Action _changed = null!;

    public SettingsView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) Load(_db.LoadSettings()); };
    }

    public void Init(Database db, Action changed, string? installedVersion = null)
    {
        var version = installedVersion ?? typeof(SettingsView).Assembly.GetName().Version?.ToString(3);
        VersionText.Text = installedVersion is not null
            ? $"Rolling Vine Stats {version}. Installed copy: updates download automatically."
            : $"Rolling Vine Stats {version}. This copy doesn't update itself; the installer from the Releases page on GitHub does.";
        _db = db; _changed = changed; Load(db.LoadSettings());
        DataFolderText.Text = $"Everything is kept in {db.Paths.DataFolder}: the database, daily backups, downloaded Amazon reports, photos and videos you added to reviews, and words added to the dictionary.";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_db.Paths.DataFolder}\"") { UseShellExecute = true });

    private void Load(AppSettings s)
    {
        SilverRed.Text = N(s.SilverPercent.RedBelow); SilverGreen.Text = N(s.SilverPercent.GreenAtOrAbove);
        GoldRed.Text = N(s.GoldPercent.RedBelow); GoldGreen.Text = N(s.GoldPercent.GreenAtOrAbove);
        CountRed.Text = N(s.GoldItemCount.RedBelow); CountGreen.Text = N(s.GoldItemCount.GreenAtOrAbove);
        WindowDays.Text = s.WindowDays.ToString();
        RollOffDays.Text = s.RollOffDays.ToString();
        BackupsToKeep.Text = s.BackupsToKeep.ToString();
        AutoReportHours.Text = s.AutoReportHours.ToString();
        SaveReviewMedia.IsChecked = s.SaveReviewMedia;
        Status.Text = "";
        Red_TextChanged(this, null!);
    }

    /// <summary>Points out a red cut-off below Amazon's own minimum: the colors would say "fine" when Amazon wouldn't.</summary>
    private void Red_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (AmazonNote is null) return; // while the page is still loading
        var low = new List<string>();
        void Check(TextBox box, double minimum, string what)
        {
            if (double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v < minimum) low.Add(what);
        }
        Check(SilverRed, AmazonRules.SilverPercent, $"Silver tier review % (Amazon requires {N(AmazonRules.SilverPercent)}%)");
        Check(GoldRed, AmazonRules.GoldPercent, $"Gold tier review % (Amazon requires {N(AmazonRules.GoldPercent)}%)");
        Check(CountRed, AmazonRules.GoldItems, $"Gold tier items requested (Amazon requires {AmazonRules.GoldItems})");
        AmazonNote.Visibility = low.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AmazonNote.Text = "Below Amazon's minimum: " + string.Join("; ", low) +
                          ". A stat between your setting and Amazon's minimum won't show red. The dashboard's 14 day safety check always uses Amazon's minimums.";
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.CurrentCulture);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();
        Threshold T(string name, TextBox red, TextBox green, double max)
        {
            if (!double.TryParse(red.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var r) ||
                !double.TryParse(green.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var g) ||
                r < 0 || g > max || r > g)
            {
                errors.Add($"{name}: enter two numbers from 0 to {max}, with \"red below\" no higher than \"green at\".");
                return new Threshold(0, 0);
            }
            return new Threshold(r, g);
        }
        int I(string name, TextBox box, int min, int max)
        {
            if (int.TryParse(box.Text, out var v) && v >= min && v <= max) return v;
            errors.Add($"{name}: enter a whole number from {min} to {max}.");
            return min;
        }

        var s = _db.LoadSettings() with
        {
            SilverPercent = T("Silver tier", SilverRed, SilverGreen, 100),
            GoldPercent = T("Gold tier", GoldRed, GoldGreen, 100),
            GoldItemCount = T("Items requested", CountRed, CountGreen, 10000),
            WindowDays = I("Rolling window", WindowDays, 1, 730),
            RollOffDays = I("Rolling off days", RollOffDays, 1, 180),
            BackupsToKeep = I("Backups to keep", BackupsToKeep, 1, 365),
            AutoReportHours = I("Download every (hours)", AutoReportHours, 0, 720),
            SaveReviewMedia = SaveReviewMedia.IsChecked == true,
        };
        if (errors.Count > 0)
        {
            MessageBox.Show(Window.GetWindow(this), string.Join("\n", errors), "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _db.SaveSettings(s);
        Status.Text = "Saved.";
        _changed();
    }

    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        _db.SaveSettings(new AppSettings());
        Load(new AppSettings());
        Status.Text = "Defaults restored.";
        _changed();
    }
}
