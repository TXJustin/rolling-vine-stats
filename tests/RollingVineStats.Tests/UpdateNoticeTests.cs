using RollingVineStats.Core;

namespace RollingVineStats.Tests;

public class UpdateNoticeTests
{
    [Theory]
    [InlineData("1.3.0", "1.4.0", true, true)]   // updated
    [InlineData("1.9.0", "1.10.0", true, true)]  // compared as numbers, not text
    [InlineData("1.4.0", "1.4.0", true, false)]  // opened again
    [InlineData("1.4.0", "1.3.0", true, false)]  // went back to an older version
    [InlineData(null, "1.4.0", true, true)]      // updated from a version that didn't record itself
    [InlineData(null, "1.4.0", false, false)]    // new installation
    public void Shown_only_on_the_first_open_after_an_update(string? last, string current, bool hasData, bool expected) =>
        Assert.Equal(expected, UpdateNotice.IsFirstOpenAfterUpdate(last, current, hasData));

    [Fact]
    public void Changelog_link_goes_to_the_versions_heading() =>
        Assert.Equal("https://github.com/someone/app/blob/HEAD/CHANGELOG.md#140",
            UpdateNotice.ChangelogUrl("https://github.com/someone/app", "1.4.0"));
}
