using RollingVineStats.Core;
using static RollingVineStats.Tests.Fixtures;

namespace RollingVineStats.Tests;

public class ReviewTests
{
    private static Database Seed(TempFolder t)
    {
        var db = t.NewDatabase();
        db.UpsertOrders(AmazonReportReader.Read(AmazonReport(t.File("r.xlsx"),
            Order("111-0000000-0000001", "B000000001", "11/01/2026", "11/02/2026", 10),
            Order("111-0000000-0000002", "B000000002", "11/03/2026", "11/04/2026", 20),
            Order("111-0000000-0000003", "B000000003", "11/05/2026", "11/06/2026", 30))).Rows);
        return db;
    }

    [Fact]
    public void Saving_a_review_marks_the_item_reviewed_and_editing_keeps_one_review()
    {
        using var t = new TempFolder();
        var db = Seed(t);
        var item = db.GetActiveItems().Single(i => i.Asin == "B000000001");

        var id1 = db.SaveReview(new Review
        {
            OrderNumber = item.OrderNumber, Asin = item.Asin, ProductName = item.ProductName,
            ReviewDate = new DateOnly(2026, 11, 10), Stars = 4, Title = "Good", Body = "First\ndraft",
        });
        var id2 = db.SaveReview(new Review
        {
            OrderNumber = item.OrderNumber, Asin = item.Asin, ProductName = item.ProductName,
            ReviewDate = new DateOnly(2026, 11, 10), Stars = 5, Title = "Great", Body = "Rewritten",
        });

        Assert.Equal(id1, id2);
        var saved = db.GetItemsWithReviews().Single(x => x.Item.Asin == "B000000001");
        Assert.True(saved.Item.IsReviewed);
        Assert.Equal((5, "Great", "Rewritten"), (saved.Review!.Stars, saved.Review.Title, saved.Review.Body));
        Assert.Single(db.GetReviews());
    }

    [Fact]
    public void Mark_reviewed_does_not_overwrite_existing_review_and_delete_unmarks()
    {
        using var t = new TempFolder();
        var db = Seed(t);
        var items = db.GetActiveItems();
        var first = items.Single(i => i.Asin == "B000000001");
        db.SaveReview(new Review { OrderNumber = first.OrderNumber, Asin = first.Asin, Title = "Keep me", Body = "text" });

        var added = db.MarkReviewed(items);

        Assert.Equal(2, added);
        Assert.All(db.GetActiveItems(), i => Assert.True(i.IsReviewed));
        Assert.Equal("Keep me", db.GetReviews().Single(r => r.OrderNumber == first.OrderNumber).Title);

        db.DeleteReviews([first.OrderNumber]);
        Assert.False(db.GetActiveItems().Single(i => i.Asin == "B000000001").IsReviewed);
    }
}
