using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SaruJL;
using SaruJL.Updates;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? sample = null, screenshot = null;
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--sample" or "--screenshot"))
            {
                Console.Error.WriteLine("WindowSmoke [--sample 20270101_163014.jsonl] [--screenshot new.png]");
                return 2;
            }
            if (args[i] == "--sample") sample = Path.GetFullPath(args[i + 1]);
            else screenshot = Path.GetFullPath(args[i + 1]);
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int result = 1;
            try
            {
                if (sample is null)
                {
                    await TestLiveFileAsync(screenshot);
                    await TestUpdateDialogsAsync();
                }
                else await CheckViewerAsync(sample, screenshot);
                Console.WriteLine(sample is null
                    ? "Window OK: live file, split ANSI, Japanese, reload, search, wrapping, JSON Lines, offline update dialogs."
                    : "Window OK: read-only SaruTerm sample, history, search, wrapping, JSON Lines.");
                result = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(result); }
        };
        return app.Run();
    }

    private static async Task TestLiveFileAsync(string? screenshot)
    {
        var folder = Directory.CreateTempSubdirectory("SaruJL-");
        string path = Path.Combine(folder.FullName, "操作ログ.jsonl");
        try { await TestReloadAsync(path, screenshot); }
        finally { File.Delete(path); folder.Delete(); }
    }

    private static async Task TestReloadAsync(string path, string? screenshot)
    {
        // Match SaruTerm's sharing mode and keep the writer open across reload.
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(file, new UTF8Encoding(false)) { AutoFlush = true };
        var time = DateTimeOffset.Parse("2027-01-01T10:00:00+09:00");
        void Record(string kind, object data)
        {
            writer.WriteLine(JsonSerializer.Serialize(new { time, @event = kind, data }));
            time = time.AddSeconds(1);
        }
        void Output(string text) => Record("output", new { text });
        Record("session.start", new { shell = "Test shell", profile = "wsl", directory = "~" });
        Record("shell.start", new { pid = 1234, cols = 100, rows = 24 });
        Output("\u001b[2J\u001b[H$ l");
        Output("s");
        Record("input", new { key = "enter", line = "$ ls" });
        Output("\r\n\u001b[3");
        Output("2m日本語の出力\u001b[0m\r\n$ exit");
        Record("input", new { key = "enter", line = "$ exit" });
        Output("\r\n\u001b[3Jlogout\u001b[H\u001b[2J");
        Record("shell.exit", new { code = 0 });
        Output("\r\n[プロセスはコード 0 で終了しました。Enter で閉じます]\r\n");
        await CheckViewerAsync(path, screenshot, () => Output("再読み込みを確認"));
    }

    private static async Task CheckViewerAsync(string path, string? screenshot, Action? append = null)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Sample not found.", path);
        var window = new MainWindow(path) { ShowActivated = false };
        window.Show();
        try
        {
            var box = window.Transcript;
            await WaitForAsync(() => window.CurrentFilePath == path && box.Text.Length > 0,
                "The startup file was not opened.");
            Check(box.IsReadOnly && window.SaruTermMenu.IsChecked, "Expected read-only transcript mode.");
            string text = box.Text;
            int ls = text.IndexOf("$ ls", StringComparison.Ordinal);
            int exit = text.IndexOf("$ exit", StringComparison.Ordinal);
            int logout = text.IndexOf("logout", StringComparison.Ordinal);
            int end = text.IndexOf("コード 0 で終了", StringComparison.Ordinal);
            Check(0 <= ls && ls < exit && exit < logout && logout < end, "Incomplete terminal history.");
            Check(!text.Contains('\u001b') && !text.Contains("session.start"), "Unexpected control codes or JSON.");
            Check(ls == text.LastIndexOf("$ ls", StringComparison.Ordinal), "Duplicate command echo.");
            if (screenshot is not null)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture((FrameworkElement)window.Content, screenshot);
            }
            if (append is not null)
            {
                Check(text.ReplaceLineEndings().Split(Environment.NewLine).Contains("日本語の出力"),
                    "ANSI color sequence split across events was not removed.");
                append();
                Click(window.ReloadMenu);
                await WaitForAsync(() => box.Text.Contains("再読み込みを確認"),
                    "Reload did not show appended output.");
            }

            string transcript = box.Text;
            window.RawMenu.IsChecked = true;
            await WaitForAsync(() => box.Text.Contains("session.start") && box.Text.Contains("shell.exit"),
                "JSON Lines mode did not show original events.");
            window.SaruTermMenu.IsChecked = true;
            await WaitForAsync(() => box.Text == transcript, "Transcript changed after switching views.");
            window.WrapMenu.IsChecked = true;
            Check(box.TextWrapping != TextWrapping.NoWrap, "Line wrapping did not turn on.");
            window.WrapMenu.IsChecked = false;
            Check(box.TextWrapping == TextWrapping.NoWrap, "Line wrapping did not turn off.");
            Click(window.SearchMenu);
            await WaitForAsync(() => window.FindBar.IsVisible, "Search did not open.");
            window.SearchBox.Text = "$ exit";
            Click(window.NextMenu);
            await WaitForAsync(() => box.SelectedText == "$ exit", "Search did not select the command.");
        }
        finally { window.Close(); }
    }

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static async Task TestUpdateDialogsAsync()
    {
        var current = GitHubUpdater.CurrentVersion;
        var newer = new Version(current.Major, current.Minor, current.Build + 1);
        await CheckDialogAsync(current, "最新版を使用しています", false);
        await CheckDialogAsync(newer, $"バージョン {newer} を利用できます", true);
        await CheckDialogAsync(null, "公開中の正式版が見つかりません", false);

        static async Task CheckDialogAsync(Version? version, string expected, bool canDownload)
        {
            var handler = new ReleaseHandler(version);
            using var updater = new GitHubUpdater(handler);
            var dialog = new UpdateDialog(updater) { ShowActivated = false };
            dialog.Show();
            try
            {
                await WaitForAsync(() => !dialog.Progress.IsIndeterminate, "Update check did not finish.");
                Check(handler.Requests == 1, "Expected only the release metadata request.");
                Check(dialog.Status.IsVisible && dialog.Status.Text.Contains(expected),
                    $"Unexpected update status: {dialog.Status.Text}");
                Check(dialog.Download.IsVisible && dialog.Download.IsEnabled == canDownload,
                    $"Unexpected download button state for {expected}.");
            }
            finally { dialog.Close(); }
        }
    }

    // No transport or package response: only the latest release query can succeed.
    private sealed class ReleaseHandler(Version? version) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            string repo = GitHubUpdater.Repository;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                $"https://api.github.com/repos/{repo}/releases/latest", "Unexpected update request.");
            if (version is null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });

            object Asset(string name) => new
            {
                name, state = "uploaded", size = 1024,
                browser_download_url = $"https://github.com/{repo}/releases/download/v{version}/{name}"
            };
            string json = JsonSerializer.Serialize(new
            {
                tag_name = $"v{version}", draft = false, prerelease = false,
                assets = new[] { Asset($"SaruJL-{version}-Update-x64.zip"), Asset($"SaruJL-{version}-Update-SHA256SUMS.txt") }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > 10) throw new TimeoutException(message);
            await Task.Delay(25);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void Capture(FrameworkElement view, string path)
    {
        view.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(view);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var image = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        png.Save(image);
    }
}
