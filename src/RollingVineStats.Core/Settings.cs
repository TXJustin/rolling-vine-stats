namespace RollingVineStats.Core;

public enum Rating { Red, Yellow, Green }

/// <summary>Below <see cref="RedBelow"/> is red, at or above <see cref="GreenAtOrAbove"/> is green, otherwise yellow.</summary>
public sealed record Threshold(double RedBelow, double GreenAtOrAbove)
{
    public Rating Rate(double value) =>
        value < RedBelow ? Rating.Red : value >= GreenAtOrAbove ? Rating.Green : Rating.Yellow;
}

public sealed record AppSettings
{
    public int WindowDays { get; init; } = 180;
    public int RollOffDays { get; init; } = 5;
    public Threshold SilverPercent { get; init; } = new(80, 84);
    public Threshold GoldPercent { get; init; } = new(90, 94);
    public Threshold GoldItemCount { get; init; } = new(80, 85);
    public int BackupsToKeep { get; init; } = 30;
    /// <summary>Download the itemized report from Amazon when the last check is at least this many hours old; 0 turns it off.</summary>
    public int AutoReportHours { get; init; } = 24;
    /// <summary>Keep copies of the photos and videos added to reviews in the review window.</summary>
    public bool SaveReviewMedia { get; init; } = true;
}
