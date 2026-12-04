using System.Diagnostics;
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
        FolderText.Text = "Data folder: " + db.Paths.DataFolder;
        RefreshSummary();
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
        RunImport(() =>
        {
            var (rows, warnings) = AmazonReportReader.Read(dlg.FileName);
            return _db.UpsertOrders(rows, warnings);
        });
    }

    private void ImportDataBlaze_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose the Data Blaze review export",
            Filter = "CSV file (*.csv)|*.csv",
        };
        if (dlg.ShowDialog(this) != true) return;
        RunImport(() =>
        {
            var (reviews, warnings) = DataBlazeReader.Read(dlg.FileName);
            return _db.ImportReviews(reviews, warnings);
        });
    }

    private void RunImport(Func<ImportResult> import)
    {
        try
        {
            var settings = _db.LoadSettings();
            _db.Backup("before-import", settings.BackupsToKeep);
            var result = import();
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
        RefreshSummary();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_db.Paths.DataFolder}\"") { UseShellExecute = true });

    private void RefreshSummary()
    {
        var s = _db.LoadSettings();
        var items = _db.GetActiveItems();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (items.Count == 0)
        {
            SummaryText.Text = "No data yet. Import your Amazon Vine itemized report to get started.";
            return;
        }
        var w = StatsCalculator.Window(items, today, s.WindowDays);
        var f = StatsCalculator.RollOff(items, today, s.WindowDays, s.RollOffDays);
        var unlinked = _db.GetUnlinkedReviews().Count;
        string Rate(Threshold t, double? v) => v is null ? "" : $"[{t.Rate(v.Value)}]";

        SummaryText.Text = $"""
            {s.WindowDays}-day window: {w.FirstDay:MM/dd/yyyy} – {w.AsOf:MM/dd/yyyy}
              Requested:  {w.Requested}  {Rate(s.GoldItemCount, w.Requested)}
              Reviewed:   {w.Reviewed}
              Review %:   {StatsCalculator.FormatPercent(w.Percent)}   silver {Rate(s.SilverPercent, w.Percent)}   gold {Rate(s.GoldPercent, w.Percent)}

            Next {f.Days} days: {f.Leaving} item(s) roll out ({f.LeavingReviewed} reviewed)
              Then:       {f.After.Requested} requested, {f.After.Reviewed} reviewed = {StatsCalculator.FormatPercent(f.After.Percent)}

            {today.Year} ETV: {StatsCalculator.YearEtv(items, today.Year):C}

            All time: {items.Count} active items, {items.Count(i => i.IsReviewed)} reviewed
            {(unlinked > 0 ? $"{unlinked} review(s) not yet matched to an order (import the earlier year's report)." : "")}
            """;
    }
}
