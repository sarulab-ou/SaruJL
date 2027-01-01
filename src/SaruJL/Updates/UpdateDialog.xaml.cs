using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;

namespace SaruJL.Updates;

public partial class UpdateDialog : Window
{
    private readonly GitHubUpdater updater;
    private readonly CancellationTokenSource cancellation = new();
    private UpdateRelease? release;

    internal UpdateDialog(GitHubUpdater updater)
    {
        this.updater = updater;
        InitializeComponent();
        VersionLabel.Text = $"現在のバージョン　{GitHubUpdater.CurrentVersion}";
        Closed += (_, _) =>
        {
            cancellation.Cancel();
            cancellation.Dispose();
        };
    }

    private async void CheckAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            release = await updater.CheckAsync(GitHubUpdater.CurrentVersion, cancellation.Token);
            Status.Text = release == null ? "最新版を使用しています。" :
                $"バージョン {release.Version} を利用できます。\n更新すると SaruJL が自動で再起動し、開いていたログを開き直します。";
            Download.IsEnabled = release != null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            Status.Text = "GitHub で公開中の正式版が見つかりませんでした。";
        }
        catch (Exception ex) { Failure(ex); }
        finally { Progress.IsIndeterminate = false; }
    }

    private async void DownloadAsync(object sender, RoutedEventArgs e)
    {
        if (release == null) return;
        Download.IsEnabled = false;
        string? package = null;
        PreparedUpdate? update = null;
        var token = cancellation.Token;
        try
        {
            Status.Text = $"バージョン {release.Version} をダウンロードしています…";
            var report = new Progress<int>(value => Progress.Value = value);
            package = await updater.DownloadAsync(release, Path.Combine(Path.GetTempPath(), "SaruJL"), report, token);
            Status.Text = "更新ファイルを検証しています…";
            Progress.IsIndeterminate = true;
            update = await Task.Run(() => UpdatePackage.Prepare(package, release.Version), token);
            token.ThrowIfCancellationRequested();
            var viewer = (MainWindow)Owner;
            UpdateLauncher.Start(update, viewer.CurrentFilePath, viewer.IsRawMode);
            update = null; // The helper owns the staged files from here.
            DialogResult = true;
        }
        catch (Exception ex) { Failure(ex); }
        finally
        {
            Progress.IsIndeterminate = false;
            try
            {
                if (update != null) Directory.Delete(update.JobDirectory, recursive: true);
                if (package != null)
                {
                    File.Delete(package);
                    string folder = Path.GetDirectoryName(package)!;
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Failure(Exception ex)
    {
        Progress.Value = 0;
        Status.Text = ex is OperationCanceledException ? "通信がタイムアウトしました。" :
            "更新を確認または適用できませんでした。\n" + ex.Message;
        Download.IsEnabled = release != null;
    }
}
