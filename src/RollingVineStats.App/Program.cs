using Velopack;

namespace RollingVineStats.App;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Must run first: the installer and updater start the app with special arguments and expect it to exit quickly.
        VelopackApp.Build().Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
