using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace SaruJL;

public partial class MainWindow : Window
{
    private const double DefaultFontSize = 16;
    private readonly string? _initialPath;
    private LogDocument? _document;
    private string _source = "";
    private MenuItem? _mode;
    private int _request;
    private bool _settingTabs;
    private readonly record struct ViewKey(MenuItem Mode, string? ServerId, string? PaneId);
    private readonly record struct Position(int Start, int Length, double Horizontal, double Vertical);
    private readonly Dictionary<ViewKey, Position> _positions = [];
    private ViewKey? _displayed;

    internal string? CurrentFilePath { get; private set; }
    internal bool IsRawMode => _mode == RawMenu;

    internal MainWindow(string? initialPath = null, bool restoreRaw = false)
    {
        InitializeComponent();
        _initialPath = initialPath;
        Transcript.FontSize = DefaultFontSize;
        (restoreRaw ? RawMenu : SaruTermMenu).IsChecked = true;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Transcript.Focus();
        if (_initialPath != null) await LoadFileAsync(_initialPath);
    }

    private async void OpenFile(object sender, RoutedEventArgs e)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SaruTerm");
        var now = DateTime.Now;
        var month = Path.Combine(folder, $"{now.Year:D4}", $"{now.Month:D2}");
        var dialog = new OpenFileDialog
        {
            Title = "ログファイルを開く",
            Filter = "JSON Lines・SaruTerm ログ|*.jsonl;*.ndjson;*.txt;*.json|すべてのファイル|*.*",
            InitialDirectory = Path.GetDirectoryName(CurrentFilePath)
                ?? (Directory.Exists(month) ? month : Directory.Exists(folder) ? folder : "")
        };
        if (dialog.ShowDialog(this) == true) await LoadFileAsync(dialog.FileName);
    }

    private async void ReloadFile(object sender, RoutedEventArgs e)
    {
        if (CurrentFilePath != null) await LoadFileAsync(CurrentFilePath);
    }

    private static string? DroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFile(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DroppedFile(e) is string file) await LoadFileAsync(file);
    }

    internal async Task LoadFileAsync(string path)
    {
        int request = ++_request;
        StatusText.Text = "読み込み中…";
        try
        {
            string fullPath = Path.GetFullPath(path);
            var result = await Task.Run(() =>
            {
                var source = LogFile.ReadSnapshot(fullPath);
                return (source, document: LogReader.Parse(source));
            });
            // A newer file selection takes precedence even if its read finished first.
            if (request != _request) return;
            bool sameFile = string.Equals(fullPath, CurrentFilePath, StringComparison.OrdinalIgnoreCase);
            if (!sameFile)
            {
                _positions.Clear();
                _displayed = null;
            }
            _source = result.source;
            _document = result.document;
            CurrentFilePath = fullPath;
            Title = $"{Path.GetFileName(fullPath)} — SaruJL";
            ReloadMenu.IsEnabled = true;
            SetTabs(_document, sameFile);
            RenderDocument();
            Transcript.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or InvalidDataException)
        {
            if (request == _request) StatusText.Text = $"ログを開けません。{ex.Message}";
        }
    }

    private void SetTabs(LogDocument document, bool sameFile)
    {
        var previous = sameFile ? (PaneTabs.SelectedItem as PaneTab)?.Pane : null;
        _settingTabs = true;
        try
        {
            if (document.Panes.Count == 0)
            {
                PaneTabs.ItemsSource = null;
                WholeMenu.Visibility = Visibility.Collapsed;
                if (_mode == WholeMenu) SaruTermMenu.IsChecked = true;
                return;
            }

            WholeMenu.Visibility = Visibility.Visible;
            var tabs = new List<PaneTab>(document.Panes.Count + 1) { new(null) };
            foreach (var pane in document.Panes) tabs.Add(new PaneTab(pane));
            int index = previous == null ? 0 : tabs.FindIndex(tab =>
                tab.Pane?.ServerId == previous.ServerId && tab.Pane.PaneId == previous.PaneId);
            if (!sameFile && string.IsNullOrWhiteSpace(document.NormalText))
                index = tabs.FindIndex(tab => !string.IsNullOrWhiteSpace(tab.Pane?.Text));
            PaneTabs.ItemsSource = tabs;
            PaneTabs.SelectedIndex = Math.Max(0, index);
        }
        finally { _settingTabs = false; }
    }

    private void SelectPane(object sender, SelectionChangedEventArgs e)
    {
        if (_settingTabs || PaneTabs.SelectedIndex < 0) return;
        RenderDocument();
        if (Mouse.LeftButton == MouseButtonState.Pressed) Transcript.Focus();
    }

    private void SelectMode(object sender, RoutedEventArgs e)
    {
        var selected = (MenuItem)sender;
        if (selected == _mode)
        {
            if (!selected.IsChecked) selected.IsChecked = true;
            return;
        }
        if (!selected.IsChecked) return;
        _mode = selected;
        foreach (MenuItem item in ModeMenu.Items)
            if (item != selected) item.IsChecked = false;
        if (!_settingTabs) RenderDocument();
    }

    private void RenderDocument()
    {
        string mode = IsRawMode ? "元の JSON Lines" : _mode == WholeMenu ? "SaruTerm 端末全体" : "SaruTerm";
        if (_document == null)
        {
            StatusText.Text = mode;
            return;
        }

        if (_displayed is ViewKey previous)
            _positions[previous] = new(Transcript.SelectionStart, Transcript.SelectionLength,
                Transcript.HorizontalOffset, Transcript.VerticalOffset);

        var tab = _mode == SaruTermMenu ? PaneTabs.SelectedItem as PaneTab : null;
        PaneTabs.Visibility = tab == null ? Visibility.Collapsed : Visibility.Visible;
        if (tab != null) PaneTabs.ScrollIntoView(tab);

        // Only the selected view needs a TextBox, even for sessions with many panes.
        string text = IsRawMode ? _source : tab == null ? _document.Text : tab.Pane?.Text ?? _document.NormalText;
        var key = new ViewKey(_mode!, tab?.Pane?.ServerId, tab?.Pane?.PaneId);
        _displayed = key;
        var position = _positions.GetValueOrDefault(key);
        Transcript.Text = text;
        int start = Math.Min(position.Start, text.Length);
        Transcript.Select(start, Math.Min(position.Length, text.Length - start));
        Transcript.ScrollToHorizontalOffset(position.Horizontal);
        Transcript.ScrollToVerticalOffset(position.Vertical);
        SearchStatus.Text = "";
        StatusText.Text = $"{mode}    ｜    {_document.Count:N0} 件    ｜    不正行 {_document.InvalidCount:N0} 件";
        if (_document.HasPendingLine) StatusText.Text += "    ｜    末尾の行は読み込み待ち";
        if (tab != null)
        {
            string origin = _document.Panes[0].IsEstimated ? "推定" : "tmux";
            StatusText.Text += $"    ｜    {origin} {_document.Panes.Count} ペイン";
            if (tab.Pane?.IsEstimated == true)
                StatusText.Text += $"    ｜    {tab.Name}";
            else if (tab.Pane != null)
                StatusText.Text += $"    ｜    {tab.Location}    {tab.Name}" + (tab.Pane.IsClosed ? "（記録終了）" : "");
        }
        if (!IsRawMode && string.IsNullOrWhiteSpace(text))
        {
            Hint.Text = tab != null ? $"「{tab.Name}」の出力は記録されていません。" :
                "SaruTerm の出力がありません。［モード］から元の JSON Lines を確認できます。";
            Hint.Visibility = Visibility.Visible;
            StatusText.Text += $"    ｜    {Hint.Text}";
        }
        else Hint.Visibility = Visibility.Collapsed;
    }

    private void OpenSearch(object sender, RoutedEventArgs e)
    {
        FindBar.Visibility = Visibility.Visible;
        if (Transcript.SelectionLength is > 0 and <= 300 && !Transcript.SelectedText.Contains('\n'))
            SearchBox.Text = Transcript.SelectedText;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void CloseSearch(object sender, RoutedEventArgs e)
    {
        FindBar.Visibility = Visibility.Collapsed;
        Transcript.Focus();
    }

    private void SearchTextChanged(object sender, TextChangedEventArgs e) => SearchStatus.Text = "";
    private void FindNext(object sender, RoutedEventArgs e) => Find(false);
    private void FindPrevious(object sender, RoutedEventArgs e) => Find(true);

    private void Find(bool backwards)
    {
        string query = SearchBox.Text;
        if (query.Length == 0)
        {
            FindBar.Visibility = Visibility.Visible;
            SearchBox.Focus();
            return;
        }

        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var text = Transcript.Text;
        int start = Transcript.SelectionStart;
        int match;
        if (backwards)
        {
            match = start > 0 ? text.LastIndexOf(query, start - 1, comparison) : -1;
            if (match < 0) match = text.LastIndexOf(query, comparison);
        }
        else
        {
            match = text.IndexOf(query, start + Transcript.SelectionLength, comparison);
            if (match < 0) match = text.IndexOf(query, comparison);
        }

        if (match < 0)
        {
            FindBar.Visibility = Visibility.Visible;
            SearchStatus.Text = "見つかりません";
            return;
        }
        SearchStatus.Text = "";
        Transcript.Select(match, query.Length);
        int line = Transcript.GetLineIndexFromCharacterIndex(match);
        if (line >= 0) Transcript.ScrollToLine(line);
    }

    private void ChangeWrapping(object sender, RoutedEventArgs e)
    {
        Transcript.TextWrapping = WrapMenu.IsChecked ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Transcript.HorizontalScrollBarVisibility = WrapMenu.IsChecked
            ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
    }

    private void Zoom(double delta) => Transcript.FontSize = Math.Clamp(Transcript.FontSize + delta, 10, 48);
    private void ZoomIn(object sender, RoutedEventArgs e) => Zoom(2);
    private void ZoomOut(object sender, RoutedEventArgs e) => Zoom(-2);
    private void ZoomReset(object sender, RoutedEventArgs e) => Transcript.FontSize = DefaultFontSize;

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        Zoom(Math.Sign(e.Delta) * 2);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var keys = Keyboard.Modifiers;
        bool shift = keys.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.O when keys == ModifierKeys.Control: OpenFile(sender, e); break;
            case Key.F when keys == ModifierKeys.Control: OpenSearch(sender, e); break;
            case Key.F5 when keys == ModifierKeys.None: ReloadFile(sender, e); break;
            case Key.Tab when PaneTabs.IsVisible && (keys & ~ModifierKeys.Shift) == ModifierKeys.Control:
                int count = PaneTabs.Items.Count;
                PaneTabs.SelectedIndex = (PaneTabs.SelectedIndex + (shift ? -1 : 1) + count) % count;
                break;
            case Key.F3 when keys is ModifierKeys.None or ModifierKeys.Shift: Find(shift); break;
            case Key.Enter when SearchBox.IsKeyboardFocused: Find(shift); break;
            case Key.Escape when FindBar.IsVisible: CloseSearch(sender, e); break;
            case Key.OemPlus or Key.Add when keys.HasFlag(ModifierKeys.Control): Zoom(2); break;
            case Key.OemMinus or Key.Subtract when keys == ModifierKeys.Control: Zoom(-2); break;
            case Key.D0 or Key.NumPad0 when keys == ModifierKeys.Control: ZoomReset(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Exit(object sender, RoutedEventArgs e) => Close();
    private void CheckForUpdates(object sender, RoutedEventArgs e) => ShowUpdateDialog();

    private void About(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        MessageBox.Show(this, $"SaruJL {version}\nJSON Lines Viewer", "バージョン情報",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
