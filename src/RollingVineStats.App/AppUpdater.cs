using System.IO;
using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace RollingVineStats.App;

/// <summary>
/// Automatic updates for the installed app (not a copy run without installing). Updates come from the GitHub repository that
/// built this copy: the release workflow stamps it in, so a fork's builds update from the fork, and a build made
/// by hand has no update source at all. RVS_UPDATE_SOURCE (a folder or a GitHub URL) overrides it for testing.
/// </summary>
public sealed class AppUpdater
{
    private readonly UpdateManager _manager;
    private VelopackAsset? _ready;

    private AppUpdater(UpdateManager manager) => _manager = manager;

    /// <summary>The GitHub repository that built this copy, or null for a build made by hand.</summary>
    public static string? RepositoryUrl { get; } =
        typeof(AppUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value is { } repo && !string.IsNullOrWhiteSpace(repo)
            ? "https://github.com/" + repo
            : null;

    /// <summary>Null when this copy can't update itself (not installed, or built without an update source).</summary>
    public static AppUpdater? Create()
    {
        try
        {
            var source = Environment.GetEnvironmentVariable("RVS_UPDATE_SOURCE");
            if (string.IsNullOrWhiteSpace(source))
            {
                if (RepositoryUrl is null) return null;
                source = RepositoryUrl;
            }
            IUpdateSource updateSource = Directory.Exists(source)
                ? new SimpleFileSource(new DirectoryInfo(source))
                : new GithubSource(source, null, false);
            var manager = new UpdateManager(updateSource);
            return manager.IsInstalled ? new AppUpdater(manager) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? CurrentVersion => _manager.CurrentVersion?.ToString();

    /// <summary>The version that has been downloaded and is waiting to be applied, if any.</summary>
    public string? ReadyVersion => _ready?.Version.ToString();

    /// <summary>Checks for a newer release and downloads it. Returns the new version, or null. Never throws.</summary>
    public async Task<string?> CheckAndDownloadAsync()
    {
        try
        {
            var info = await _manager.CheckForUpdatesAsync();
            if (info is null) return null;
            await _manager.DownloadUpdatesAsync(info);
            _ready = info.TargetFullRelease;
            return ReadyVersion;
        }
        catch (Exception)
        {
            return null; // offline, GitHub unavailable, etc.: try again later
        }
    }

    /// <summary>Installs the downloaded update and starts the new version. Exits this process.</summary>
    public void ApplyAndRestart()
    {
        if (_ready is not null) _manager.ApplyUpdatesAndRestart(_ready);
    }

    /// <summary>Installs the downloaded update once the app has closed, without restarting it.</summary>
    public void ApplyOnExit()
    {
        if (_ready is not null) _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: false);
    }
}
