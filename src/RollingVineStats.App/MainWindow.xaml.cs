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
        Dashboard.Init(db, RefreshAll);
        Items.Init(db, RefreshAll);
        SettingsPage.Init(db, RefreshAll);
        RefreshAll();
    }

    /// <summary>Called whenever data or settings change so every tab shows current numbers.</summary>
    private void RefreshAll()
    {
        var last = _db.LastImported();
        LastImportText.Text = last is null
            ? "No Amazon report imported yet"
            : $"Amazon report last imported {last:MM/dd/yyyy h:mm tt}";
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
        try
        {
            var (rows, warnings) = AmazonReportReader.Read(dlg.FileName);
            _db.Backup("before-import", _db.LoadSettings().BackupsToKeep);
            var result = _db.UpsertOrders(rows, warnings);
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
    }

    private void WriteReview_Click(object sender, RoutedEventArgs e) => ReviewWindow.Open(_db, RefreshAll, null);

    private void OpenFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_db.Paths.DataFolder}\"") { UseShellExecute = true });
}
