namespace RollingVineStats.Core;

public sealed record WindowStats(DateOnly AsOf, DateOnly FirstDay, int Requested, int Reviewed)
{
    /// <summary>Review percentage (0–100), or null when nothing was requested.</summary>
    public double? Percent => Requested == 0 ? null : 100.0 * Reviewed / Requested;
}

public sealed record RollOffForecast(int Days, int Leaving, int LeavingReviewed, WindowStats After);

/// <summary>
/// A requirement that would drop below Amazon's minimum: on <see cref="FirstDay"/> it would be <see cref="ValueThen"/>;
/// at the end of the period it would be <see cref="ValueAtEnd"/>, still below the minimum or (after a dip) back above it.
/// </summary>
public sealed record Shortfall(Requirement Requirement, string Label, int FirstDay, string ValueThen, bool BelowAtEnd, string ValueAtEnd);

/// <summary>
/// Amazon Vine's own requirements over its 180-day window: 80% reviewed to stay in the program, and for Gold
/// 90% reviewed and at least 80 items requested. Unlike the colors, these aren't user settings: if Amazon
/// changes its rules, change them here.
/// </summary>
public static class AmazonRules
{
    public const int WindowDays = 180;
    public const double SilverPercent = 80;
    public const double GoldPercent = 90;
    public const int GoldItems = 80;

    /// <summary>Settings whose red cut-offs are exactly Amazon's minimums, for the calculations that take settings.</summary>
    public static readonly AppSettings Minimums = new()
    {
        WindowDays = WindowDays,
        SilverPercent = new(SilverPercent, SilverPercent),
        GoldPercent = new(GoldPercent, GoldPercent),
        GoldItemCount = new(GoldItems, GoldItems),
    };
}

/// <summary>The three requirements the dashboard rates.</summary>
public enum Requirement { GoldItems, SilverRate, GoldRate }

public static class StatsCalculator
{
    public static Threshold ThresholdFor(this AppSettings s, Requirement r) => r switch
    {
        Requirement.GoldItems => s.GoldItemCount,
        Requirement.SilverRate => s.SilverPercent,
        _ => s.GoldPercent,
    };

    /// <summary>True when the window is below the requirement's minimum (red). A rate with no items isn't rated.</summary>
    public static bool IsRed(AppSettings s, Requirement r, WindowStats w) => r == Requirement.GoldItems
        ? s.GoldItemCount.Rate(w.Requested) == Rating.Red
        : w.Percent is { } p && s.ThresholdFor(r).Rate(p) == Rating.Red;

    /// <summary>
    /// The first day, 1 … <paramref name="days"/>, on which the requirement would be below its minimum if nothing new
    /// were requested or reviewed; null if it never is. Every day is checked: a rate can dip below and come back up.
    /// </summary>
    public static int? FirstRedDay(IReadOnlyCollection<Item> items, DateOnly today, AppSettings s, Requirement r, int days)
    {
        for (var d = 1; d <= days; d++)
            if (IsRed(s, r, RollOff(items, today, s.WindowDays, d).After)) return d;
        return null;
    }

    /// <summary>How many more items would have to be requested for the count to reach its minimum (0 if it already does).</summary>
    public static int ItemsToRequest(AppSettings s, WindowStats w)
    {
        var n = 0;
        while (s.GoldItemCount.Rate(w.Requested + n) == Rating.Red) n++;
        return n;
    }

    /// <summary>
    /// How many of the window's unreviewed items would have to be reviewed for the rate to reach its minimum
    /// (0 if it already does; null if even reviewing them all wouldn't).
    /// </summary>
    public static int? ReviewsNeeded(AppSettings s, Requirement r, WindowStats w)
    {
        if (w.Requested == 0) return 0;
        var t = s.ThresholdFor(r);
        for (var n = 0; w.Reviewed + n <= w.Requested; n++)
            if (t.Rate(100.0 * (w.Reviewed + n) / w.Requested) != Rating.Red) return n;
        return null;
    }

    /// <summary>How far ahead the dashboard's safety check looks, whatever roll-off period the user has chosen.</summary>
    public const int WarningDays = 14;

    /// <summary>
    /// The requirements that would drop below Amazon's minimums on any day in the next <paramref name="days"/> days if
    /// nothing new were requested or reviewed, including ones that dip below and come back up before the end.
    /// Always Amazon's rules, never the user's color settings.
    /// </summary>
    public static IReadOnlyList<Shortfall> Shortfalls(IReadOnlyCollection<Item> items, DateOnly today, int days = WarningDays)
    {
        var s = AmazonRules.Minimums;
        var end = RollOff(items, today, s.WindowDays, days).After;
        var list = new List<Shortfall>();
        foreach (var (r, label) in new[] { (Requirement.GoldItems, "Gold items requested"), (Requirement.SilverRate, "Silver review rate"), (Requirement.GoldRate, "Gold review rate") })
        {
            if (FirstRedDay(items, today, s, r, days) is not { } day) continue;
            var then = RollOff(items, today, s.WindowDays, day).After;
            string Value(WindowStats w) => r == Requirement.GoldItems ? w.Requested.ToString() : FormatPercent(w.Percent);
            list.Add(new Shortfall(r, label, day, Value(then), IsRed(s, r, end), Value(end)));
        }
        return list;
    }

    /// <summary>
    /// Items count in the window when their order date is within the last <paramref name="windowDays"/> days,
    /// including <paramref name="asOf"/> itself (so a 180-day window is asOf-179 … asOf).
    /// </summary>
    public static WindowStats Window(IEnumerable<Item> items, DateOnly asOf, int windowDays)
    {
        var first = asOf.AddDays(-(windowDays - 1));
        var inWindow = items.Where(i => i.OrderDate >= first && i.OrderDate <= asOf).ToList();
        return new WindowStats(asOf, first, inWindow.Count, inWindow.Count(i => i.IsReviewed));
    }

    /// <summary>What the window will look like <paramref name="days"/> days from now if no new items are requested.</summary>
    public static RollOffForecast RollOff(IReadOnlyCollection<Item> items, DateOnly today, int windowDays, int days)
    {
        var known = items.Where(i => i.OrderDate <= today).ToList();
        var now = Window(known, today, windowDays);
        var later = Window(known, today.AddDays(days), windowDays);
        var leaving = known.Where(i => i.OrderDate >= now.FirstDay && i.OrderDate < later.FirstDay).ToList();
        return new RollOffForecast(days, leaving.Count, leaving.Count(i => i.IsReviewed), later);
    }

    /// <summary>
    /// ETV for a calendar year. Amazon counts an item in the year it shipped (title transfers on delivery);
    /// items not yet shipped are counted by order date.
    /// </summary>
    public static decimal YearEtv(IEnumerable<Item> items, int year) =>
        items.Where(i => (i.ShippedDate ?? i.OrderDate).Year == year).Sum(i => i.EstimatedTaxValue);

    /// <summary>Shows one decimal place, truncated so a value just under a cutoff (79.96%) never displays as the cutoff (80.0%).</summary>
    public static string FormatPercent(double? p) =>
        p is null ? "—" : (Math.Floor(p.Value * 10) / 10).ToString("0.0") + "%";
}
