using System.Diagnostics;
using System.Windows;
using SaruJL.Updates;

namespace SaruJL;

public partial class MainWindow
{
    private void ShowUpdateDialog()
    {
        // Other instances from the same installation can keep the app files locked.
        foreach (var process in Process.GetProcessesByName("SaruJL"))
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId &&
                        string.Equals(process.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                    {
                        MessageBox.Show(this, "ほかの SaruJL ウィンドウを閉じてから、もう一度お試しください。",
                            "SaruJL の更新", MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        using var updater = new GitHubUpdater();
        if (new UpdateDialog(updater) { Owner = this }.ShowDialog() == true)
            Application.Current.Shutdown();
    }
}
