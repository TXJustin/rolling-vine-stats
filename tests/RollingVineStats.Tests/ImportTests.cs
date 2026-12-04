using RollingVineStats.Core;
using static RollingVineStats.Tests.Fixtures;

namespace RollingVineStats.Tests;

public class ImportTests
{
    [Fact]
    public void Reads_amazon_layout_and_skips_footnotes()
    {
        using var t = new TempFolder();
        var file = AmazonReport(t.File("r.xlsx"),
            Order("111-0000000-0000001", "B000000001", "01/06/2026", "01/07/2026", 16.99),
            Order("114-0000000-0000002", "B000000002", "03/04/2026", "03/04/2026", 7.99),
            Cancel("114-0000000-0000002", "B000000002", "03/04/2026", "04/05/2026", 7.99));

        var (rows, warnings) = AmazonReportReader.Read(file);

        Assert.Equal(3, rows.Count);
        Assert.Empty(warnings);
        Assert.Equal(new DateOnly(2026, 1, 6), rows[0].OrderDate);
        Assert.Equal(16.99m, rows[0].EstimatedTaxValue);
        Assert.Equal(OrderTypes.Cancellation, rows[2].OrderType);
        Assert.Null(rows[2].ShippedDate);
        Assert.Equal(new DateOnly(2026, 4, 5), rows[2].CancelledDate);
    }

    [Fact]
    public void Rejects_a_file_that_is_not_a_vine_report()
    {
        using var t = new TempFolder();
        var path = t.File("other.xlsx");
        using (var wb = new ClosedXML.Excel.XLWorkbook())
        {
            wb.AddWorksheet("x").Cell(1, 1).Value = "hello";
            wb.SaveAs(path);
        }
        Assert.Throws<ImportException>(() => AmazonReportReader.Read(path));
    }

    [Fact]
    public void Cancelled_orders_are_excluded_and_reimport_adds_nothing()
    {
        using var t = new TempFolder();
        var db = t.NewDatabase();
        var file = AmazonReport(t.File("r.xlsx"),
            Order("111-0000000-0000001", "B000000001", "01/06/2026", "01/07/2026", 16.99),
            Order("114-0000000-0000002", "B000000002", "03/04/2026", "03/04/2026", 7.99),
            Cancel("114-0000000-0000002", "B000000002", "03/04/2026", "04/05/2026", 7.99));

        var first = db.UpsertOrders(AmazonReportReader.Read(file).Rows);
        var second = db.UpsertOrders(AmazonReportReader.Read(file).Rows);

        Assert.Equal(3, first.Added);
        Assert.Equal(0, second.Added);
        Assert.Equal(3, second.Unchanged);
        var item = Assert.Single(db.GetActiveItems());
        Assert.Equal("111-0000000-0000001", item.OrderNumber);
    }

    [Fact]
    public void Newer_report_updates_changed_fields_like_shipped_date()
    {
        using var t = new TempFolder();
        var db = t.NewDatabase();
        db.UpsertOrders(AmazonReportReader.Read(AmazonReport(t.File("a.xlsx"),
            Order("111-0000000-0000001", "B000000001", "11/20/2026", null, 20))).Rows);
        var result = db.UpsertOrders(AmazonReportReader.Read(AmazonReport(t.File("b.xlsx"),
            Order("111-0000000-0000001", "B000000001", "11/20/2026", "11/22/2026", 20),
            Order("111-0000000-0000003", "B000000003", "11/23/2026", null, 5))).Rows);

        Assert.Equal((1, 1), (result.Added, result.Updated));
        Assert.Equal(new DateOnly(2026, 11, 22), db.GetActiveItems().Single(i => i.Asin == "B000000001").ShippedDate);
    }

    [Fact]
    public void Data_blaze_csv_with_multiline_reviews_links_to_orders_by_asin()
    {
        using var t = new TempFolder();
        var csv = t.File("reviews.csv");
        File.WriteAllText(csv,
            "﻿id,ASIN,Date,Item,Price,Stars,Review Title,Review\r\n" +
            "a1,B000000001,01/09/2026,Thing,,4,Nice,\"Line one\nLine \"\"two\"\"\"\r\n" +
            "a2,,,,,,,\r\n" +
            "a3,B0FXGVGNFC,01/05/2026,Old item,$9.99,,Untitled,From last year\r\n");
        var db = t.NewDatabase();
        db.UpsertOrders(AmazonReportReader.Read(AmazonReport(t.File("r.xlsx"),
            Order("111-0000000-0000001", "B000000001", "01/06/2026", "01/07/2026", 16.99),
            Order("111-0000000-0000002", "B000000002", "01/06/2026", "01/07/2026", 5))).Rows);

        var (reviews, warnings) = DataBlazeReader.Read(csv);
        var result = db.ImportReviews(reviews);
        var again = db.ImportReviews(DataBlazeReader.Read(csv).Reviews);

        Assert.Equal(2, reviews.Count);
        Assert.Equal("Line one\nLine \"two\"", reviews[0].Body);
        Assert.Null(reviews[1].Stars);
        Assert.Contains(warnings, w => w.Contains("no star rating"));
        Assert.Equal(2, result.Added);
        Assert.Equal(2, again.Skipped);
        Assert.True(db.GetActiveItems().Single(i => i.Asin == "B000000001").IsReviewed);
        Assert.False(db.GetActiveItems().Single(i => i.Asin == "B000000002").IsReviewed);
        Assert.Equal("B0FXGVGNFC", Assert.Single(db.GetUnlinkedReviews()).Asin);
    }

    [Fact]
    public void Review_imported_before_its_order_links_when_the_report_arrives()
    {
        using var t = new TempFolder();
        var db = t.NewDatabase();
        db.ImportReviews([new Review { Asin = "B000000009", Source = "datablaze", ReviewDate = new DateOnly(2025, 12, 20) }]);
        Assert.Single(db.GetUnlinkedReviews());

        db.UpsertOrders(AmazonReportReader.Read(AmazonReport(t.File("2025.xlsx"),
            Order("111-0000000-0000009", "B000000009", "12/10/2025", "12/12/2025", 30))).Rows);

        Assert.Empty(db.GetUnlinkedReviews());
        Assert.True(db.GetActiveItems().Single().IsReviewed);
    }

    [Fact]
    public void Settings_round_trip_and_backups_are_pruned()
    {
        using var t = new TempFolder();
        var db = t.NewDatabase();
        db.SaveSettings(new AppSettings { RollOffDays = 7, SilverPercent = new Threshold(81, 85) });
        var s = db.LoadSettings();
        Assert.Equal(7, s.RollOffDays);
        Assert.Equal(new Threshold(81, 85), s.SilverPercent);

        for (var i = 0; i < 3; i++) { db.Backup($"t{i}", keep: 2); Thread.Sleep(1100); }
        Assert.Equal(2, Directory.GetFiles(db.Paths.BackupFolder).Length);
    }
}
