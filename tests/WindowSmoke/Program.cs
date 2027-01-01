using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        bool tmux = false;
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || args[i] is not ("--sample" or "--tmux" or "--screenshot")
                || (args[i] != "--screenshot" && sample != null))
            {
                Console.Error.WriteLine("WindowSmoke [--sample sample.jsonl | --tmux tmux.jsonl] [--screenshot new.png]");
                return 2;
            }
            string path = Path.GetFullPath(args[i + 1]);
            if (args[i] == "--screenshot") screenshot = path;
            else
            {
                sample = path;
                tmux = args[i] == "--tmux";
            }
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
                    await TestLivePanesAsync();
                    await TestUpdateDialogsAsync();
                    Console.WriteLine("Window OK: live file, live and estimated panes, split ANSI, Japanese, reload, search, wrapping, JSON Lines, offline update dialogs.");
                }
                else if (tmux)
                {
                    await CheckTmuxAsync(sample, screenshot);
                    Console.WriteLine("Window OK: normal terminal, five panes, whole terminal, JSON Lines, search, copy, F5.");
                }
                else
                {
                    await CheckViewerAsync(sample, screenshot);
                    Console.WriteLine("Window OK: read-only SaruTerm sample, history, search, wrapping, JSON Lines.");
                }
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
            Check(!window.PaneTabs.IsVisible, "A non-tmux log should not show tabs.");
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

    private static async Task TestLivePanesAsync()
    {
        var folder = Directory.CreateTempSubdirectory("SaruJL-live-");
        string path = Path.Combine(folder.FullName, "panes.jsonl");
        string legacy = Path.Combine(folder.FullName, "legacy.txt");
        var window = new MainWindow { ShowActivated = false, Width = 810 };
        window.Show();
        try
        {
            // Several identical titles in a narrow window. The last pane's metadata is late.
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            void Record(string kind, object data) =>
                writer.WriteLine(JsonSerializer.Serialize(new { @event = kind, data }));
            for (int i = 0; i < 24; i++)
                Record("tmux.pane.open", new { serverId = "s", sessionId = "$1", pane = $"%{i}", title = "work" });
            Record("tmux.output", new { serverId = "s", sessionId = "$1", pane = "%24", text = "first" });
            writer.Write("{\"event\":\"tmux.output\",\"data\":{");
            await window.LoadFileAsync(path);
            var tabs = window.PaneTabs;
            var box = window.Transcript;
            Check(tabs.Items.Count == 26 && tabs.SelectedIndex == 25 && box.Text == "first" &&
                window.StatusText.Text.Contains("読み込み待ち"), "Missing provisional pane or partial line status.");
            box.Select(1, 3);
            tabs.SelectedIndex = 1;
            Check(box.Text.Length == 0 && box.SelectionLength == 0, "Pane selection leaked.");
            tabs.SelectedIndex = 25;
            Check(box.SelectedText == "irs", "Selection not restored after a tab switch.");
            writer.WriteLine("\"serverId\":\"s\",\"sessionId\":\"$1\",\"pane\":\"%24\",\"text\":\" second\"}}");
            Record("tmux.pane.update", new { serverId = "s", sessionId = "$1", pane = "%24", title = "work" });
            Record("tmux.output", new { serverId = "s2", sessionId = "$1", pane = "%24", text = "other" });
            await window.LoadFileAsync(path);
            Check(tabs.Items.Count == 27 && tabs.SelectedIndex == 25 && box.Text == "first second" &&
                box.SelectedText == "irs" && ((PaneTab)tabs.SelectedItem).Label == "work" &&
                !window.StatusText.Text.Contains("読み込み待ち"), "Live pane reload or metadata update failed.");
            tabs.SelectedIndex = 26;
            Check(box.Text == "other" && box.SelectionLength == 0, "Reused ID on another server.");
            window.WholeMenu.IsChecked = true;
            File.WriteAllText(legacy, """{"event":"output","data":{"text":"plain"}}""");
            await window.LoadFileAsync(legacy);
            Check(!tabs.IsVisible && window.SaruTermMenu.IsChecked && box.Text == "plain", "Stale tabs in a legacy log.");
            await CheckEstimatedPanesAsync(window, legacy);
        }
        finally
        {
            window.Close();
            File.Delete(path);
            File.Delete(legacy);
            folder.Delete();
        }
    }

    private static async Task CheckEstimatedPanesAsync(MainWindow window, string path)
    {
        var log = new StringBuilder();
        var time = DateTimeOffset.Parse("2027-01-01T10:00:00+09:00");
        void Record(string kind, object data)
        {
            log.AppendLine(JsonSerializer.Serialize(new { time, @event = kind, data }));
            time = time.AddMilliseconds(20);
        }
        void Output(string text) => Record("output", new { text });
        Record("shell.start", new { cols = 81, rows = 12 });
        Output("before\r\n");
        Output("\x1b[?1049h\x1b[2J");
        // Two lines per side scroll up one row per frame. Only screen output is recorded.
        for (int first = 1; first <= 3; first++)
        {
            var frame = new StringBuilder();
            for (int row = 1; row <= 11; row++)
            {
                string left = row <= 2 ? $"left {first + row - 1}" : "";
                string right = row <= 2 ? $"right {first + row - 1}" : "";
                frame.Append($"\x1b[{row};1H{left,-40}│{right,-40}");
            }
            Output(frame.Append("\x1b[12;1H[work] 0:sh*").ToString());
        }
        Output("\x1b[?1049l");
        Output("after\r\n");
        File.WriteAllText(path, log.ToString());
        await window.LoadFileAsync(path);

        var tabs = window.PaneTabs;
        var box = window.Transcript;
        Check(tabs.IsVisible && tabs.Items.Count == 3 && tabs.SelectedIndex == 0 &&
            box.Text.ReplaceLineEndings("\n") == "before\nafter\n", "Estimated panes leaked into the normal terminal.");
        void CheckSide(string side, string text) =>
            Check(tabs.IsVisible && tabs.SelectedItem is PaneTab { Pane.IsEstimated: true } tab &&
                tab.Label == $"{side}（推定）" && box.Text.ReplaceLineEndings("\n").TrimEnd() == text,
                $"Estimated {side} pane label, selection or history was incorrect.");
        tabs.SelectedIndex = 1;
        CheckSide("左", "left 1\nleft 2\nleft 3\nleft 4");
        tabs.SelectedIndex = 2;
        const string rightHistory = "right 1\nright 2\nright 3\nright 4";
        CheckSide("右", rightHistory);
        window.WholeMenu.IsChecked = true;
        Check(!tabs.IsVisible && box.Text.Contains("│") && box.Text.Contains("[work] 0:sh*"), "Missing full tmux screen.");
        window.SaruTermMenu.IsChecked = true;
        CheckSide("右", rightHistory);
        window.RawMenu.IsChecked = true;
        Check(!tabs.IsVisible && box.Text == log.ToString(), "Inferred panes changed the raw log.");
        window.SaruTermMenu.IsChecked = true;
        CheckSide("右", rightHistory);
        await ReloadWithF5Async(window);
        CheckSide("右", rightHistory);
    }

    private static async Task CheckTmuxAsync(string path, string? screenshot)
    {
        string raw = File.ReadAllText(path).ReplaceLineEndings("\n");
        const string start = "通常端末 開始\n$ tmux attach -t lab\n";
        const string reconnect = "通常端末 再接続前\n";
        const string change = "通常端末 別サーバーへ\n";
        const string end = "通常端末 終了\n";
        const string whole = start + "RAW-1 4 ペイン\n" + reconnect + "RAW-2 再描画\n" + change + "RAW-3 別サーバー\n" + end;
        (string Title, string Id, string? Server, string Text)[] expected =
        [
            ("通常端末", "", null, start + reconnect + change + end),
            ("build", "%0", "s120-100000", "build 成功\nbuild 再開\n"),
            ("server", "%1", "s120-100000", "server 200 OK\nserver 204\n"),
            ("experiment", "%2", "s120-100000", "experiment 測定 1\nexperiment 移動後\n"),
            ("watch", "%3", "s120-100000", "watch 90%\n"),
            ("deploy", "%0", "s245-200000", "deploy 完了\n")
        ];
        var window = new MainWindow(path) { ShowActivated = false };
        var tabs = window.PaneTabs;
        var box = window.Transcript;
        string Text() => box.Text.ReplaceLineEndings("\n");
        void CheckTabs()
        {
            Check(tabs.IsVisible && tabs.Items.Count == expected.Length, "Expected the terminal and five pane tabs.");
            for (int i = 0; i < expected.Length; i++)
            {
                var want = expected[i];
                var tab = (PaneTab)tabs.Items[i];
                Check(tab.Label == want.Title && tab.Pane?.ServerId == want.Server && tab.Id == want.Id,
                    $"Incorrect label or pane identity for {want.Title}.");
                if (want.Server != null)
                    Check(tab.Details.Contains(want.Server), $"Missing server in {want.Title} tooltip.");
                if (want.Title == "experiment")
                    Check(tab.Pane is { WindowId: "@1", IsClosed: true } && tab.Location.Contains("analysis"),
                        "The moved and closed pane lost its metadata.");
                tabs.SelectedIndex = i;
                Check(box.IsReadOnly && Text() == want.Text, $"Missing, mixed or duplicate output in {want.Title}.");
            }
        }
        void CheckBuild() => Check(tabs.IsVisible && tabs.SelectedIndex == 1 && Text() == expected[1].Text,
            "The selected build pane was not preserved.");

        window.Show();
        try
        {
            await WaitForAsync(() => window.CurrentFilePath == path, "The tmux sample was not opened.");
            Check(window.SaruTermMenu.IsChecked && tabs.SelectedIndex == 0, "Expected the normal terminal at startup.");
            CheckTabs();
            tabs.SelectedIndex = 1;
            CheckBuild();
            if (screenshot is not null)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture((FrameworkElement)window.Content, screenshot);
            }

            window.WholeMenu.IsChecked = true;
            Check(!tabs.IsVisible && Text() == whole, "Whole terminal should contain all and only output events.");
            window.SaruTermMenu.IsChecked = true;
            CheckBuild();
            window.RawMenu.IsChecked = true;
            Check(!tabs.IsVisible && Text() == raw, "JSON Lines mode did not preserve the source records.");
            window.SaruTermMenu.IsChecked = true;
            CheckBuild();

            Click(window.SearchMenu);
            window.SearchBox.Text = "deploy 完了";
            Click(window.NextMenu);
            Check(window.SearchStatus.Text == "見つかりません", "Search leaked into a different pane.");
            window.SearchBox.Text = "build 再開";
            Click(window.NextMenu);
            Check(box.SelectedText == "build 再開", "The matching text was not selected.");
            CheckCopy(box, "build 再開");
            CheckBuild();

            await ReloadWithF5Async(window);
            CheckBuild();
            CheckTabs();
        }
        finally { window.Close(); }
    }

    private static async Task ReloadWithF5Async(MainWindow window)
    {
        // The sample is immutable. Observe the read itself to avoid accepting a no-op.
        var status = window.StatusText;
        string initial = status.Text;
        bool started = false;
        var text = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))!;
        void OnStatusChanged(object? sender, EventArgs e) => started |= status.Text == "読み込み中…";
        text.AddValueChanged(status, OnStatusChanged);
        try
        {
            var f5 = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.F5)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            window.RaiseEvent(f5);
            Check(f5.Handled && started, "F5 did not start a reload.");
            await WaitForAsync(() => status.Text == initial, "The tmux reload did not finish.");
        }
        finally { text.RemoveValueChanged(status, OnStatusChanged); }
    }

    private static void CheckCopy(TextBox box, string expected)
    {
        string? copied = null;
        void Intercept(object sender, DataObjectCopyingEventArgs e)
        {
            e.CancelCommand(); // Inspect WPF's copy payload without changing the system clipboard.
            if (e.DataObject is DataObject data) copied = data.GetText();
        }
        DataObject.AddCopyingHandler(box, Intercept);
        try { ApplicationCommands.Copy.Execute(null, box); }
        finally { DataObject.RemoveCopyingHandler(box, Intercept); }
        Check(copied == expected, "Copy did not contain exactly the selected text from this pane.");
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
