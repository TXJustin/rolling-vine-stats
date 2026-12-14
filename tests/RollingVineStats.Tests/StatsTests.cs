using RollingVineStats.Core;
using static RollingVineStats.Tests.Fixtures;

namespace RollingVineStats.Tests;

public class StatsTests
{
    private static readonly DateOnly Today = new(2026, 12, 3);

    [Fact]
    public void Window_of_180_days_includes_today_and_179_days_back()
    {
        var first = Today.AddDays(-179).ToString("yyyy-MM-dd"); // 2026-06-07
        var tooOld = Today.AddDays(-180).ToString("yyyy-MM-dd");
        Item[] items = [Item(first, true), Item(tooOld, true), Item("2026-12-03", false)];

        var w = StatsCalculator.Window(items, Today, 180);

        Assert.Equal(new DateOnly(2026, 6, 7), w.FirstDay);
        Assert.Equal(2, w.Requested);
        Assert.Equal(1, w.Reviewed);
        Assert.Equal(50.0, w.Percent);
    }

    [Fact]
    public void Spec_example_100_items_80_reviewed_minus_5_unreviewed_leaving()
    {
        var items = new List<Item>();
        // 5 unreviewed items that leave the window within 5 days.
        for (var i = 0; i < 5; i++) items.Add(Item(Today.AddDays(-179 + i).ToString("yyyy-MM-dd"), false));
        // 95 recent items, 80 reviewed. (The spec's 95 / 75 example has 5 *reviewed* items leaving.)
        for (var i = 0; i < 95; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 80));

        var now = StatsCalculator.Window(items, Today, 180);
        var f = StatsCalculator.RollOff(items, Today, 180, 5);

        Assert.Equal((100, 80), (now.Requested, now.Reviewed));
        Assert.Equal(5, f.Leaving);
        Assert.Equal(0, f.LeavingReviewed);
        Assert.Equal((95, 80), (f.After.Requested, f.After.Reviewed));
    }

    [Fact]
    public void Spec_example_reviewed_items_leaving_lowers_the_rate()
    {
        var items = new List<Item>();
        for (var i = 0; i < 5; i++) items.Add(Item(Today.AddDays(-179 + i).ToString("yyyy-MM-dd"), true));
        for (var i = 0; i < 95; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 75));

        var f = StatsCalculator.RollOff(items, Today, 180, 5);

        Assert.Equal((95, 75), (f.After.Requested, f.After.Reviewed));
        Assert.Equal("78.9%", StatsCalculator.FormatPercent(f.After.Percent));
    }

    [Fact]
    public void Year_etv_uses_shipped_date_and_falls_back_to_order_date()
    {
        Item[] items =
        [
            Item("2025-12-30", true, 10m, shipped: "2026-01-02"), // ordered 2025, shipped 2026 -> 2026
            Item("2025-12-01", true, 99m, shipped: "2025-12-02"),
            Item("2026-11-30", false, 5.5m),                       // not shipped yet -> order year
        ];
        Assert.Equal(15.5m, StatsCalculator.YearEtv(items, 2026));
        Assert.Equal(99m, StatsCalculator.YearEtv(items, 2025));
    }

    [Theory]
    [InlineData(79.99, Rating.Red)]
    [InlineData(80.0, Rating.Yellow)]
    [InlineData(83.99, Rating.Yellow)]
    [InlineData(84.0, Rating.Green)]
    public void Silver_thresholds_have_no_gaps(double value, Rating expected) =>
        Assert.Equal(expected, new AppSettings().SilverPercent.Rate(value));

    [Theory]
    [InlineData(79, Rating.Red)]
    [InlineData(80, Rating.Yellow)]
    [InlineData(84, Rating.Yellow)]
    [InlineData(85, Rating.Green)]
    public void Gold_item_count_thresholds(int count, Rating expected) =>
        Assert.Equal(expected, new AppSettings().GoldItemCount.Rate(count));

    [Fact]
    public void Safety_check_looks_14_days_ahead_against_amazons_minimums_not_the_users_colors()
    {
        var items = new List<Item>();
        // 10 reviewed items that roll off on day 9.
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-171).ToString("yyyy-MM-dd"), true));
        for (var i = 0; i < 85; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 76));

        // 85 items is still above Amazon's 80 and 89.4% clears Silver's 80%, but not Gold's 90%.
        Assert.Equal([new Shortfall(Requirement.GoldRate, "Gold review rate", 9, "89.4%", true, "89.4%")],
            StatsCalculator.Shortfalls(items, Today));
    }

    [Fact]
    public void Safety_check_lists_each_requirement_and_nothing_when_all_is_well()
    {
        var few = Enumerable.Range(0, 70).Select(i => Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 50)).ToList();
        Assert.Equal(
            ["Gold items requested: 70", "Silver review rate: 71.4%", "Gold review rate: 71.4%"],
            StatsCalculator.Shortfalls(few, Today).Select(x => $"{x.Label}: {x.ValueAtEnd}"));

        var fine = Enumerable.Range(0, 100).Select(i => Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), true)).ToList();
        Assert.Empty(StatsCalculator.Shortfalls(fine, Today));
    }

    [Fact]
    public void Safety_check_catches_a_dip_that_recovers_before_day_14()
    {
        var items = new List<Item>();
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-176).ToString("yyyy-MM-dd"), true));  // leave on day 4
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-173).ToString("yyyy-MM-dd"), false)); // leave on day 7
        for (var i = 0; i < 80; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 71));

        var silver = Assert.Single(StatsCalculator.Shortfalls(items, Today), x => x.Requirement == Requirement.SilverRate);
        Assert.Equal((4, "78.8%", false, "88.7%"), (silver.FirstDay, silver.ValueThen, silver.BelowAtEnd, silver.ValueAtEnd));
    }

    [Fact]
    public void First_red_day_finds_the_day_a_requirement_drops_below_its_minimum()
    {
        var items = new List<Item>();
        // 10 reviewed items roll off on day 9, taking the rate from 90.5% to 89.4%.
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-171).ToString("yyyy-MM-dd"), true));
        for (var i = 0; i < 85; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 76));
        var s = new AppSettings();

        Assert.Equal(9, StatsCalculator.FirstRedDay(items, Today, s, Requirement.GoldRate, 20));
        Assert.Null(StatsCalculator.FirstRedDay(items, Today, s, Requirement.GoldRate, 8));
        Assert.Null(StatsCalculator.FirstRedDay(items, Today, s, Requirement.SilverRate, 20));
        Assert.Null(StatsCalculator.FirstRedDay(items, Today, s, Requirement.GoldItems, 20));
    }

    [Fact]
    public void First_red_day_catches_a_rate_that_dips_and_recovers()
    {
        var items = new List<Item>();
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-176).ToString("yyyy-MM-dd"), true));  // leave on day 4
        for (var i = 0; i < 10; i++) items.Add(Item(Today.AddDays(-173).ToString("yyyy-MM-dd"), false)); // leave on day 7
        for (var i = 0; i < 80; i++) items.Add(Item(Today.AddDays(-i).ToString("yyyy-MM-dd"), i < 71));
        var s = new AppSettings();

        // 81% today, 78.9% from day 4, 88.8% from day 7.
        Assert.Equal(4, StatsCalculator.FirstRedDay(items, Today, s, Requirement.SilverRate, 10));
        Assert.False(StatsCalculator.IsRed(s, Requirement.SilverRate, StatsCalculator.RollOff(items, Today, 180, 10).After));
    }

    [Fact]
    public void Remediation_counts_what_it_takes_to_get_out_of_red()
    {
        var s = new AppSettings(); // red below 80 items, 80% Silver, 90% Gold
        var w = new WindowStats(Today, Today.AddDays(-179), Requested: 70, Reviewed: 50); // 71.4%

        Assert.Equal(10, StatsCalculator.ItemsToRequest(s, w));
        Assert.Equal(6, StatsCalculator.ReviewsNeeded(s, Requirement.SilverRate, w));  // 56 / 70 = 80.0%
        Assert.Equal(13, StatsCalculator.ReviewsNeeded(s, Requirement.GoldRate, w));   // 63 / 70 = 90.0%
        Assert.Equal(0, StatsCalculator.ItemsToRequest(s, w with { Requested = 85 }));
    }

    [Fact]
    public void Percent_display_never_rounds_up_across_a_cutoff()
    {
        Assert.Equal("79.9%", StatsCalculator.FormatPercent(79.96));
        Assert.Equal("—", StatsCalculator.FormatPercent(null));
    }
}
