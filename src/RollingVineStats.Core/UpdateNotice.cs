namespace RollingVineStats.Core;

/// <summary>Decides when to point out, once, that the app has been updated.</summary>
public static class UpdateNotice
{
    /// <summary>
    /// True when the app is running a newer version than the last time it was opened. Versions before this notice
    /// existed recorded nothing (<paramref name="lastOpened"/> is null), so then it's an update if the app
    /// already <paramref name="hasData"/>, and a new installation if not.
    /// </summary>
    public static bool IsFirstOpenAfterUpdate(string? lastOpened, string current, bool hasData)
    {
        if (lastOpened is null) return hasData;
        return Version.TryParse(lastOpened, out var before) && Version.TryParse(current, out var now) && now > before;
    }

    /// <summary>The changelog on GitHub, at the version's own heading ("## 1.4.0" has the anchor #140).</summary>
    public static string ChangelogUrl(string repositoryUrl, string version) =>
        $"{repositoryUrl.TrimEnd('/')}/blob/HEAD/CHANGELOG.md#{version.Replace(".", "")}";
}
