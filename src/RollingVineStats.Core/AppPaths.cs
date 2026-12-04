namespace RollingVineStats.Core;

/// <summary>Where the app keeps its data: Documents (shell:Personal)\Rolling Vine Stats.</summary>
public sealed class AppPaths
{
    public AppPaths(string? dataFolder = null)
    {
        DataFolder = dataFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rolling Vine Stats");
    }

    public string DataFolder { get; }
    public string DatabasePath => Path.Combine(DataFolder, "RollingVineStats.db");
    public string BackupFolder => Path.Combine(DataFolder, "Backups");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataFolder);
        Directory.CreateDirectory(BackupFolder);
    }
}
