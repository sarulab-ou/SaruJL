using System.Text.Json;

namespace SaruJL;

internal sealed record TmuxPane(string ServerId, string PaneId, string SessionId, string SessionName,
    string WindowId, string WindowName, string Title, string Command, string Text, bool IsClosed,
    bool IsEstimated = false);

// One instance per file. Session and window membership can change independently
// of the pane identity. A new server can reuse all three tmux IDs.
internal sealed class TmuxLog
{
    private sealed class WindowInfo(string id)
    {
        public string Id { get; } = id;
        public string Name = "";
        public bool Closed;
    }

    private sealed class History
    {
        public string Session = "", Title = "", Command = "";
        public WindowInfo? Window;
        public bool Closed;
        public readonly SaruTermTranscript Transcript = new();
    }

    private readonly Dictionary<(string Server, string Session), string> sessions = [];
    private readonly Dictionary<(string Server, string Window), WindowInfo> windows = [];
    private readonly OrderedDictionary<(string Server, string Pane), History> panes = new();
    private readonly HashSet<History> writing = [];
    private long? interval;

    private static long? IntervalId(JsonElement data, string field) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(field, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0 ? id : null;

    public bool IsMarked(JsonElement data) =>
        interval.HasValue && IntervalId(data, "tmuxInterval") == interval;

    public bool Detach(JsonElement data)
    {
        if (interval.HasValue && IntervalId(data, "intervalId") is long id && id != interval) return false;
        EndInterval();
        return true;
    }

    public void EndInterval()
    {
        interval = null;
        foreach (var pane in writing) pane.Transcript.Seal();
        writing.Clear();
    }

    private WindowInfo Window(string server, string id)
    {
        if (!windows.TryGetValue((server, id), out var window))
            windows.Add((server, id), window = new(id));
        return window;
    }

    public bool Record(string kind, JsonElement data)
    {
        var server = data.StringField("serverId");
        var session = data.StringField("sessionId");
        if (kind == "tmux.attach")
        {
            EndInterval();
            interval = IntervalId(data, "intervalId");
        }
        if (kind is "tmux.attach" or "tmux.session.update")
        {
            if (server is { Length: > 0 } && session is { Length: > 0 } && data.StringField("sessionName") is string name)
                sessions[(server, session)] = name;
            return kind != "tmux.attach" || interval.HasValue;
        }
        if (string.IsNullOrWhiteSpace(server)) return false;
        var windowId = data.StringField("windowId");
        if (kind is "tmux.window.open" or "tmux.window.update" or "tmux.window.close")
        {
            if (string.IsNullOrWhiteSpace(windowId)) return false;
            if (kind == "tmux.window.close")
            {
                // Reopening a window must not reopen its previous panes implicitly.
                if (windows.Remove((server, windowId), out var old)) old.Closed = true;
            }
            else if (data.StringField("windowName") is string name) Window(server, windowId).Name = name;
            return true;
        }

        var id = data.StringField("pane");
        if (string.IsNullOrWhiteSpace(id)) return false;
        var text = kind == "tmux.output" ? data.StringField("text") : null;
        if (kind == "tmux.output" && text == null) return false;
        if (!panes.TryGetValue((server, id), out var pane))
        {
            if (kind == "tmux.pane.close") return true;
            panes.Add((server, id), pane = new());
        }
        if (kind == "tmux.pane.close")
        {
            pane.Closed = true;
            pane.Transcript.Seal();
            return true;
        }

        if (!string.IsNullOrWhiteSpace(session)) pane.Session = session;
        // Output may still carry the old window ID after a move. Prefer pane metadata.
        if (!string.IsNullOrWhiteSpace(windowId) && (text == null || pane.Window == null))
            pane.Window = Window(server, windowId);
        pane.Closed = false;
        if (text != null)
        {
            writing.Add(pane);
            pane.Transcript.Write(text);
        }
        else
        {
            pane.Title = data.StringField("title") ?? pane.Title;
            pane.Command = data.StringField("command") ?? pane.Command;
        }
        return true;
    }

    public IReadOnlyList<TmuxPane> BuildPanes() => panes.Select(entry =>
    {
        var (server, id) = entry.Key;
        var pane = entry.Value;
        return new TmuxPane(server, id, pane.Session, sessions.GetValueOrDefault((server, pane.Session), ""),
            pane.Window?.Id ?? "", pane.Window?.Name ?? "", pane.Title, pane.Command,
            pane.Transcript.ToString(), pane.Closed || pane.Window?.Closed == true);
    }).ToArray();
}
