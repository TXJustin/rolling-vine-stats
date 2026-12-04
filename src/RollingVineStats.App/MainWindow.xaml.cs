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
        TopNav.SelectedIndex = 0;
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
}
