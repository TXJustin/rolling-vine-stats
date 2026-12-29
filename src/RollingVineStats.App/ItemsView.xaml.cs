using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RollingVineStats.Core;

namespace RollingVineStats.App;

/// <summary>One line in the item list.</summary>
public sealed class ItemRow(ItemWithReview x, DateOnly windowFirstDay, int windowDays)
{
    public Item Item { get; } = x.Item;
    public Review? Review { get; } = x.Review;
    public DateTime OrderDate => Item.OrderDate.ToDateTime(TimeOnly.MinValue);
    public string Product => Item.ProductName;
    public decimal Etv => Item.EstimatedTaxValue;
    public string ReviewedMark => Item.IsReviewed ? "✓" : IsDraft ? "Draft" : "";
    public bool IsDraft => Review is { IsDraft: true } r && (r.Title.Length > 0 || r.Body.Length > 0 || r.Stars is not null);
    public int Stars => Review?.Stars ?? 0;
    public string StarsText => Review?.Stars is int s ? new string('★', s) + new string('☆', 5 - s) : "";
    public bool InWindow => Item.OrderDate >= windowFirstDay;
    public DateTime? LeavesWindow => InWindow ? Item.OrderDate.AddDays(windowDays).ToDateTime(TimeOnly.MinValue) : null;

    public bool Matches(string q) =>
        q.Length == 0
        || Item.ProductName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
        || Item.Asin.Contains(q, StringComparison.OrdinalIgnoreCase)
        || Item.OrderNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
        || (Review?.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
        || (Review?.Body.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false);
}

public partial class ItemsView : UserControl
{
    private Database _db = null!;
    private Action _changed = null!;
    private readonly ObservableCollection<ItemRow> _rows = [];
    private readonly ICollectionView _view;
    private readonly Button[] _starButtons = new Button[5];

    private ItemRow? _current;   // item shown in the editor
    private int? _stars;
    private bool _loading;       // true while filling the editor, so field events don't mark it dirty
    private bool _dirty;
    private bool _reselecting;   // true while restoring selection after a refresh

    public ItemsView()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.SortDescriptions.Add(new SortDescription(nameof(ItemRow.OrderDate), ListSortDirection.Descending));
        _view.Filter = o => o is ItemRow r && PassesFilter(r);
        Grid.ItemsSource = _view;

        for (var i = 0; i < 5; i++)
        {
            var value = i + 1;
            var b = new Button
            {
                Content = "☆", FontSize = 22, Padding = new Thickness(2, -4, 2, 0), Margin = new Thickness(0, 0, 2, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = $"{value} star{(value == 1 ? "" : "s")}",
            };
            b.Click += (_, _) => { _stars = _stars == value ? null : value; ShowStars(); MarkDirty(); };
            _starButtons[i] = b;
            StarPanel.Children.Add(b);
        }
    }

    public void Init(Database db, Action changed)
    {
        _db = db;
        _changed = changed;
        SpellingMenu.Attach(db.Paths.DataFolder, TitleBox, BodyBox);
    }

    // ------------------------------------------------------------ list

    public void Refresh()
    {
        var s = _db.LoadSettings();
        var first = DateOnly.FromDateTime(DateTime.Today).AddDays(-(s.WindowDays - 1));
        var selected = Grid.SelectedItems.Cast<ItemRow>().Select(r => r.Item.OrderNumber).ToHashSet();

        _reselecting = true;
        _rows.Clear();
        foreach (var x in _db.GetItemsWithReviews()) _rows.Add(new ItemRow(x, first, s.WindowDays));
        foreach (var r in _rows.Where(r => selected.Contains(r.Item.OrderNumber))) Grid.SelectedItems.Add(r);
        _reselecting = false;

        if (_current is not null)
        {
            _current = _rows.FirstOrDefault(r => r.Item.OrderNumber == _current.Item.OrderNumber);
            if (_current is null) ShowEditor(null);
            else if (!_dirty) ShowEditor(_current);
        }
        UpdateCount();
    }

    /// <summary>Saves the rows currently listed (same filter, search and sort order) as XLSX or CSV.</summary>
    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var rows = _view.Cast<ItemRow>().Select(r => new ExportRow(
            r.Item.OrderDate, r.Item.OrderNumber, r.Item.Asin, r.Item.ProductName, r.Item.ShippedDate,
            r.Item.EstimatedTaxValue, r.Item.IsReviewed, r.Review?.ReviewDate, r.Review?.Stars,
            r.Review?.Title, r.Review?.Body,
            r.LeavesWindow is { } d ? DateOnly.FromDateTime(d) : null)).ToList();
        if (rows.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this)!, "There are no items in the list to export. Change the filter or search first.",
                "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export items and reviews",
            Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV, comma-separated (*.csv)|*.csv",
            FileName = $"Rolling Vine Stats items {DateTime.Today:yyyy-MM-dd}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            AddExtension = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (dlg.FilterIndex == 2 || dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                ItemsExporter.WriteCsv(dlg.FileName, rows);
            else
                ItemsExporter.WriteXlsx(dlg.FileName, rows);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this)!, "The file couldn't be saved. If it's open in Excel, close it and try again.\n\n" + ex.Message,
                "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(Window.GetWindow(this)!, $"Exported {rows.Count} item{(rows.Count == 1 ? "" : "s")} to {System.IO.Path.GetFileName(dlg.FileName)}.\n\nOpen it now?",
                "Export", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
    }

    private bool PassesFilter(ItemRow r)
    {
        var ok = FilterBox.SelectedIndex switch
        {
            0 => r.InWindow,
            1 => !r.Item.IsReviewed,
            2 => r.Item.IsReviewed,
            _ => true,
        };
        return ok && r.Matches(SearchBox.Text.Trim());
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _view is null) return;
        _view.Refresh();
        UpdateCount();
    }

    private void UpdateCount()
    {
        var shown = _view.Cast<ItemRow>().ToList();
        CountText.Text = $"{shown.Count} item{(shown.Count == 1 ? "" : "s")}, {shown.Count(r => r.Item.IsReviewed)} reviewed";
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_reselecting) return;
        var sel = Grid.SelectedItems.Cast<ItemRow>().ToList();
        MarkButton.IsEnabled = sel.Any(r => !r.Item.IsReviewed);
        var next = sel.Count == 1 ? sel[0] : null;
        if (next?.Item.OrderNumber == _current?.Item.OrderNumber && next is not null) return;

        if (_dirty && _current is not null &&
            Ask($"Save your changes to the review of \"{Short(_current.Product)}\"?", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            SaveCurrent();
            Dispatcher.BeginInvoke(_changed);
        }
        _dirty = false;
        if (sel.Count > 1)
        {
            ShowEditor(null);
            EmptyText.Text = $"{sel.Count} items selected.";
        }
        else ShowEditor(next);
    }

    private void MarkReviewed_Click(object sender, RoutedEventArgs e)
    {
        var items = Grid.SelectedItems.Cast<ItemRow>().Where(r => !r.Item.IsReviewed).Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        if (items.Count > 1 && Ask($"Mark {items.Count} items as reviewed?", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _db.MarkReviewed(items);
        _changed();
    }

    // ------------------------------------------------------------ editor

    private void ShowEditor(ItemRow? row)
    {
        _current = row;
        _dirty = false;
        if (row is null)
        {
            Editor.Visibility = Visibility.Collapsed;
            EmptyText.Visibility = Visibility.Visible;
            EmptyText.Text = "Select an item to see or edit its review.";
            return;
        }
        _loading = true;
        Editor.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        ProductText.Text = row.Product;
        ProductText.ToolTip = row.Product;
        DetailsRun.Text = $"Ordered {row.Item.OrderDate:MM/dd/yyyy} · {row.Item.Asin} · {row.Etv:C} · ";
        _stars = row.Review?.Stars;
        ShowStars();
        SubmittedBox.IsChecked = row.Item.IsReviewed;
        DateBox.SelectedDate = row.Review?.ReviewDate?.ToDateTime(TimeOnly.MinValue);
        TitleBox.Text = row.Review?.Title ?? "";
        BodyBox.Text = row.Review?.Body ?? "";
        _loading = false;
        DeleteButton.IsEnabled = row.Review is not null;
        var media = ReviewMedia.SavedFiles(_db.Paths.DataFolder, row.Item.Asin);
        MediaLine.Visibility = media.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MediaRun.Text = "Saved with this review: " + ReviewMedia.Describe(media) + " · ";
        EditorStatus.Text = row.Review switch
        {
            null => "Not reviewed yet.",
            { IsDraft: true } when row.IsDraft => "Draft: doesn't count as reviewed yet.",
            { IsDraft: true } => "Not reviewed yet.",
            { Source: "manual", Body: "" } => "Marked as reviewed. No review text was saved for this item.",
            _ => "",
        };
        UpdateEditorState();
    }

    private void OpenMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var folder = ReviewMedia.MediaFolder(_db.Paths.DataFolder, _current.Item.Asin);
        if (System.IO.Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private void ShowStars()
    {
        for (var i = 0; i < 5; i++) _starButtons[i].Content = _stars > i ? "★" : "☆";
    }

    private void Field_Changed(object sender, RoutedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_loading || _current is null) return;
        _dirty = true;
        UpdateEditorState();
    }

    private void UpdateEditorState()
    {
        SaveButton.IsEnabled = _dirty;
        RevertButton.IsEnabled = _dirty;
        TitleCount.Text = $"{TitleBox.Text.Length} characters";
        var words = BodyBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        BodyCount.Text = $"{words} words · {BodyBox.Text.Length} characters";
    }

    private void SaveCurrent()
    {
        if (_current is null) return;
        var date = DateBox.SelectedDate is DateTime d ? DateOnly.FromDateTime(d) : DateOnly.FromDateTime(DateTime.Today);
        _db.SaveReview(new Review
        {
            OrderNumber = _current.Item.OrderNumber,
            Asin = _current.Item.Asin,
            ProductName = _current.Item.ProductName,
            ReviewDate = date,
            Stars = _stars,
            Title = TitleBox.Text.Trim(),
            Body = BodyBox.Text.Trim(),
            Source = "app",
            IsDraft = SubmittedBox.IsChecked != true,
        });
        _dirty = false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        _changed();
        EditorStatus.Text = SubmittedBox.IsChecked == true ? "Saved." : "Saved as a draft. It doesn't count as reviewed yet.";
    }

    private void Revert_Click(object sender, RoutedEventArgs e) => ShowEditor(_current);

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var text = string.IsNullOrWhiteSpace(TitleBox.Text) ? BodyBox.Text : TitleBox.Text.Trim() + "\r\n\r\n" + BodyBox.Text;
        if (text.Length == 0) return;
        Clipboard.SetText(text);
        EditorStatus.Text = "Copied to the clipboard.";
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Review is null) return;
        var hasText = _current.Review.Body.Length > 0 || _current.Review.Title.Length > 0;
        var msg = hasText
            ? $"Delete the saved review of \"{Short(_current.Product)}\"? The text cannot be recovered (except from a backup), and the item will count as not reviewed."
            : $"Mark \"{Short(_current.Product)}\" as not reviewed?";
        if (Ask(msg, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _db.DeleteReviews([_current.Item.OrderNumber]);
        _dirty = false;
        _changed();
    }

    private void WriteOnAmazon_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (_dirty && Ask("Save your changes here first?", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            SaveCurrent();
            _changed();
        }
        ReviewWindow.Open(_db, _changed, _current.Item.Asin);
    }

    private void ProductLink_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        Process.Start(new ProcessStartInfo($"https://www.amazon.com/dp/{_current.Item.Asin}") { UseShellExecute = true });
    }

    /// <summary>Called before the window closes. Returns false to keep it open.</summary>
    public bool ConfirmLeave()
    {
        if (!_dirty || _current is null) return true;
        var answer = Ask($"Save your changes to the review of \"{Short(_current.Product)}\" before closing?", MessageBoxButton.YesNoCancel);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) SaveCurrent();
        return true;
    }

    private MessageBoxResult Ask(string text, MessageBoxButton buttons, MessageBoxImage icon = MessageBoxImage.Question) =>
        MessageBox.Show(Window.GetWindow(this), text, "Rolling Vine Stats", buttons, icon);

    private static string Short(string s) => s.Length <= 60 ? s : s[..57] + "…";
}
