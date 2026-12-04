using System.Windows;
using RollingVineStats.Core;

namespace RollingVineStats.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Database db;
        try
        {
            db = new Database(new AppPaths());
            db.BackupIfDue(db.LoadSettings().BackupsToKeep);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Rolling Vine Stats could not open its data folder:\n\n{ex.Message}",
                "Rolling Vine Stats", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        new MainWindow(db).Show();
    }
}
