using System.IO;
using Microsoft.Web.WebView2.Core;

namespace RollingVineStats.App;

/// <summary>
/// The one browser profile (Amazon sign-in, cookies) shared by the review window and the report download.
/// It lives in local app data, not the synced Documents folder.
/// </summary>
internal static class BrowserProfile
{
    public static string Folder =>
        Environment.GetEnvironmentVariable("RVS_BROWSER_PROFILE") // separate profile for testing
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rolling Vine Stats", "Browser");

    private static Task<CoreWebView2Environment>? _environment;

    public static Task<CoreWebView2Environment> EnvironmentAsync() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Folder);
}
