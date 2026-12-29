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
        var waiting = _db.GetWaitingReviews().Count(r => !r.IsDraft);
        if (waiting > 0)
            WindowSub.Text += $"\n{waiting} review{(waiting == 1 ? " is" : "s are")} saved for items not in your imported Amazon reports yet. " +
                              "They'll count once you import a newer report.";

        CurrentTiles.Children.Clear();
        CurrentTiles.Children.Add(Ui.Tile("Items requested", w.Requested.ToString(), "",
            s.GoldItemCount.Rate(w.Requested), tier: "Gold tier"));
        CurrentTiles.Children.Add(Ui.Tile("Items reviewed", w.Reviewed.ToString(),
            $"{w.Requested - w.Reviewed} still to review"));
        AddPercentTiles(CurrentTiles, s, w);

        // Always 14 days ahead and against Amazon's own minimums, whatever the projection and color settings are.
        const int days = StatsCalculator.WarningDays;
        var shortfalls = StatsCalculator.Shortfalls(items, today);
        WarningSection.Visibility = shortfalls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningHeading.Text = $"Automatic {days} day safety check against Amazon requirements";
        WarningIntro.Text = shortfalls.Any(x => x.BelowAtEnd)
            ? $"With no new activity in {days} days these items will fall below minimum requirements:"
            : $"With no new activity these items will dip below minimum requirements within {days} days:";
        WarningList.Children.Clear();
        foreach (var x in shortfalls)
        {
            var text = x.BelowAtEnd
                ? $"{x.Label}: {x.ValueAtEnd}" + (x.FirstDay > 1 && x.FirstDay < days ? $" (below minimum from day {x.FirstDay})" : "")
                : $"{x.Label}: {x.ValueThen} on day {x.FirstDay} (back up to {x.ValueAtEnd} by day {days})";
            WarningList.Children.Add(new TextBlock { Text = text, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        }

        DaysBox.Text = s.RollOffDays.ToString();
        var leaving = items.Where(i => i.OrderDate >= w.FirstDay && i.OrderDate < f.After.FirstDay)
            .OrderBy(i => i.OrderDate).ToList();
        RollSummary.Text = f.Leaving == 0
            ? $"No items roll off by {f.After.AsOf:MM/dd/yyyy}."
            : $"{f.Leaving} item{(f.Leaving == 1 ? "" : "s")} roll off by {f.After.AsOf:MM/dd/yyyy} " +
              $"({f.LeavingReviewed} reviewed, {f.Leaving - f.LeavingReviewed} not). " +
              "If you request and review nothing new, you'd then have:";
        // Every day of the period is checked. A stat that's red at the end but went red sooner, or that dips below its
        // minimum and comes back up before the end, is drawn as a starburst saying which day.
        string? Warning(Requirement r)
        {
            if (StatsCalculator.FirstRedDay(items, today, s, r, s.RollOffDays) is not { } d || d == s.RollOffDays) return null;
            return StatsCalculator.IsRed(s, r, f.After) ? $"Warning: This occurs on day {d}" : $"Warning: Below minimum on day {d}";
        }
        ForecastTiles.Children.Clear();
        ForecastTiles.Children.Add(Ui.Circle("Items requested", f.After.Requested.ToString(), "",
            s.GoldItemCount.Rate(f.After.Requested), tier: "Gold tier", warning: Warning(Requirement.GoldItems)));
        ForecastTiles.Children.Add(Ui.Circle("Items reviewed", f.After.Reviewed.ToString(),
            $"{f.After.Requested - f.After.Reviewed} still to review"));
        AddPercentTiles(ForecastTiles, s, f.After, round: true, warning: Warning);
        ShowRemedies(s, f.After);
        RemedyHeading.Text = $"Remediation - for your {s.RollOffDays} day projection:";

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

    private static void AddPercentTiles(Panel panel, AppSettings s, WindowStats w, bool round = false,
        Func<Requirement, string?>? warning = null)
    {
        FrameworkElement Make(string value, string caption, Rating? rating, string? tier, Requirement? r) => round
            ? Ui.Circle("Review rate", value, caption, rating, tier: tier, warning: r is { } x ? warning?.Invoke(x) : null)
            : Ui.Tile("Review rate", value, caption, rating, tier: tier);
        if (w.Percent is null)
        {
            panel.Children.Add(Make("—", "No items in the window", null, null, null));
            return;
        }
        panel.Children.Add(Make(Ui.Pct(w.Percent), "", s.SilverPercent.Rate(w.Percent.Value), "Silver tier", Requirement.SilverRate));
        panel.Children.Add(Make(Ui.Pct(w.Percent), "", s.GoldPercent.Rate(w.Percent.Value), "Gold tier", Requirement.GoldRate));
    }

    /// <summary>For each projected stat that's red, what it would take to bring it up to the user's red cutoff.</summary>
    private void ShowRemedies(AppSettings s, WindowStats after)
    {
        RemedyList.Children.Clear();
        void Add(int n, string rest)
        {
            var tb = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            tb.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(n.ToString())));
            tb.Inlines.Add(new System.Windows.Documents.Run(rest));
            RemedyList.Children.Add(tb);
        }
        static string Num(double v) => v.ToString("0.##");

        if (StatsCalculator.IsRed(s, Requirement.GoldItems, after))
        {
            var n = StatsCalculator.ItemsToRequest(s, after);
            Add(n, $" item{(n == 1 ? " needs" : "s need")} to be requested to reach your configured threshold of {Num(s.GoldItemCount.RedBelow)} items.");
        }
        foreach (var (r, tier) in new[] { (Requirement.SilverRate, "Silver"), (Requirement.GoldRate, "Gold") })
        {
            if (!StatsCalculator.IsRed(s, r, after)) continue;
            var threshold = Num(s.ThresholdFor(r).RedBelow);
            if (StatsCalculator.ReviewsNeeded(s, r, after) is { } n)
                Add(n, $" item{(n == 1 ? " needs a review" : "s need reviews")} to reach your configured {tier} threshold of {threshold}%.");
            else
                RemedyList.Children.Add(new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap,
                    Text = $"Reviewing every item still wouldn't reach your configured {tier} threshold of {threshold}%." });
        }
        RemedySection.Visibility = RemedyList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
