namespace RollingVineStats.Core;

public static class OrderTypes
{
    public const string Order = "ORDER";
    public const string Cancellation = "CANCELLATION";
}

/// <summary>One row from the Amazon Vine itemized report, stored exactly as Amazon provided it.</summary>
public sealed record OrderRow(
    string OrderNumber,
    string Asin,
    string ProductName,
    string OrderType,
    DateOnly OrderDate,
    DateOnly? ShippedDate,
    DateOnly? CancelledDate,
    decimal EstimatedTaxValue);

/// <summary>A non-cancelled requested item, with whether it has been reviewed.</summary>
public sealed record Item(
    string OrderNumber,
    string Asin,
    string ProductName,
    DateOnly OrderDate,
    DateOnly? ShippedDate,
    decimal EstimatedTaxValue,
    bool IsReviewed);

public sealed class Review
{
    public long Id { get; set; }
    public string? OrderNumber { get; set; }
    public string Asin { get; set; } = "";
    public string ProductName { get; set; } = "";
    public DateOnly? ReviewDate { get; set; }
    public int? Stars { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    /// <summary>Saved here but not submitted to Amazon yet, so its item doesn't count as reviewed.</summary>
    public bool IsDraft { get; set; }
    public string Source { get; set; } = "app";
    public string? ExternalId { get; set; }
}

public sealed record ImportResult(int Added, int Updated, int Unchanged, int Skipped, IReadOnlyList<string> Warnings)
{
    public override string ToString() =>
        $"{Added} added, {Updated} updated, {Unchanged} already up to date" +
        (Skipped > 0 ? $", {Skipped} skipped" : "");
}

public sealed record ItemWithReview(Item Item, Review? Review);

/// <summary>What a review of an ASIN should be attached to. <see cref="Item"/> is null when the ASIN is not in any imported report yet.</summary>
public sealed record ReviewTarget(string Asin, Item? Item, Review? Existing);
