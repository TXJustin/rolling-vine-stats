using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RollingVineStats.Core;

namespace RollingVineStats.App;

public partial class DashboardView : UserControl
{
    private Database _db = null!;
    private Action _changed = null!;

    public DashboardView() => InitializeComponent();

    public void Init(Database db, Action changed) { _db = db; _changed = changed; }

    public void Refresh()
    {
        var s = _db.LoadSettings();
        var items = _db.GetActiveItems();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var w = StatsCalculator.Window(items, today, s.WindowDays);
        var f = StatsCalculator.RollOff(items, today, s.WindowDays, s.RollOffDays);

        WindowHeading.Text = $"Current {s.WindowDays}-day window";
        WindowSub.Text = $"Items ordered {w.FirstDay:MM/dd/yyyy} – {w.AsOf:MM/dd/yyyy}; cancelled orders removed from counts";
        var waiting = _db.GetWaitingReviews().Count;
        if (waiting > 0)
            WindowSub.Text += $"\n{waiting} review{(waiting == 1 ? " is" : "s are")} saved for items not in your imported Amazon reports yet. " +
                              "They'll count once you import a newer report.";

        CurrentTiles.Children.Clear();
        CurrentTiles.Children.Add(Ui.Tile("Items requested", w.Requested.ToString(), "",
            s.GoldItemCount.Rate(w.Requested), tier: "Gold tier"));
        CurrentTiles.Children.Add(Ui.Tile("Items reviewed", w.Reviewed.ToString(),
            $"{w.Requested - w.Reviewed} still to review"));
        AddPercentTiles(CurrentTiles, s, w);

        // Always 14 days ahead, whatever period the projection below is set to.
        var shortfalls = StatsCalculator.Shortfalls(items, today, s);
        WarningSection.Visibility = shortfalls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningHeading.Text = $"With no new activity in {StatsCalculator.WarningDays} days these items will fall below minimum requirements:";
        WarningList.Children.Clear();
        foreach (var x in shortfalls)
            WarningList.Children.Add(new TextBlock { Text = $"{x.Label}: {x.Value}", FontSize = 15, Margin = new Thickness(0, 2, 0, 2) });

        DaysBox.Text = s.RollOffDays.ToString();
        var leaving = items.Where(i => i.OrderDate >= w.FirstDay && i.OrderDate < f.After.FirstDay)
            .OrderBy(i => i.OrderDate).ToList();
        RollSummary.Text = f.Leaving == 0
            ? $"No items roll off by {f.After.AsOf:MM/dd/yyyy}."
            : $"{f.Leaving} item{(f.Leaving == 1 ? "" : "s")} roll off by {f.After.AsOf:MM/dd/yyyy} " +
              $"({f.LeavingReviewed} reviewed, {f.Leaving - f.LeavingReviewed} not). " +
              "If you request and review nothing new, you'd then have:";
        ForecastTiles.Children.Clear();
        ForecastTiles.Children.Add(Ui.Circle("Items requested", f.After.Requested.ToString(), "",
            s.GoldItemCount.Rate(f.After.Requested), tier: "Gold tier"));
        ForecastTiles.Children.Add(Ui.Circle("Items reviewed", f.After.Reviewed.ToString(),
            $"{f.After.Requested - f.After.Reviewed} still to review"));
        AddPercentTiles(ForecastTiles, s, f.After, round: true);

        LeavingList.Children.Clear();
        foreach (var i in leaving)
        {
            LeavingList.Children.Add(new TextBlock
            {
                Text = $"{(i.IsReviewed ? "✓" : "✗")}  rolls off {i.OrderDate.AddDays(s.WindowDays):MM/dd}   {i.ProductName}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = 0.8,
                Margin = new Thickness(0, 1, 0, 1),
                ToolTip = i.ProductName,
            });
        }

        EtvHeading.Text = $"Estimated taxable value · {today.Year}";
        EtvTiles.Children.Clear();
        EtvTiles.Children.Add(Borderless(Ui.Tile($"{today.Year} ETV", StatsCalculator.YearEtv(items, today.Year).ToString("C"),
            "Calendar year, counted by shipped date", width: 260)));
        if (today.Month <= 3)
            EtvTiles.Children.Add(Borderless(Ui.Tile($"{today.Year - 1} ETV", StatsCalculator.YearEtv(items, today.Year - 1).ToString("C"),
                "Last year, for tax time", width: 260)));
    }

    /// <summary>The ETV is shown as plain text on the page background, without a card around it.</summary>
    private static Border Borderless(Border tile)
    {
        tile.ClearValue(Border.BackgroundProperty);
        tile.ClearValue(Border.BorderBrushProperty);
        tile.BorderThickness = new Thickness(0);
        tile.Padding = new Thickness(0, 0, 24, 0);
        return tile;
    }

    private static void AddPercentTiles(Panel panel, AppSettings s, WindowStats w, bool round = false)
    {
        Border Make(string value, string caption, Rating? rating, string? tier) => round
            ? Ui.Circle("Review rate", value, caption, rating, tier: tier)
            : Ui.Tile("Review rate", value, caption, rating, tier: tier);
        if (w.Percent is null)
        {
            panel.Children.Add(Make("—", "No items in the window", null, null));
            return;
        }
        panel.Children.Add(Make(Ui.Pct(w.Percent), "", s.SilverPercent.Rate(w.Percent.Value), "Silver tier"));
        panel.Children.Add(Make(Ui.Pct(w.Percent), "", s.GoldPercent.Rate(w.Percent.Value), "Gold tier"));
    }

    private void SetDays(int days)
    {
        days = Math.Clamp(days, 1, 180);
        var s = _db.LoadSettings();
        if (s.RollOffDays != days) _db.SaveSettings(s with { RollOffDays = days });
        _changed();
    }

    private void Minus_Click(object sender, RoutedEventArgs e) => SetDays(_db.LoadSettings().RollOffDays - 1);
    private void Plus_Click(object sender, RoutedEventArgs e) => SetDays(_db.LoadSettings().RollOffDays + 1);

    private void DaysBox_Commit(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(DaysBox.Text.Trim(), out var d)) SetDays(d);
        else DaysBox.Text = _db.LoadSettings().RollOffDays.ToString();
    }

    private void DaysBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { DaysBox_Commit(sender, e); DaysBox.SelectAll(); }
        else if (e.Key == Key.Escape) { DaysBox.Text = _db.LoadSettings().RollOffDays.ToString(); DaysBox.SelectAll(); }
    }

    // Clicking into the box selects the number, so typing replaces it.
    private void DaysBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => DaysBox.SelectAll();

    private void DaysBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DaysBox.IsKeyboardFocusWithin) return;
        DaysBox.Focus();
        e.Handled = true;
    }
}
