using System.Windows;

namespace SaruJL;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var restoreRaw = Environment.GetEnvironmentVariable("SARUJL_RESTORE_RAW") == "1";
        new MainWindow(e.Args.FirstOrDefault(), restoreRaw).Show();
    }
}
