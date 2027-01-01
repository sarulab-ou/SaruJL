using System.IO;
using System.Text.Json;
using SaruJL;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}
static string Record(string kind, object data) => JsonSerializer.Serialize(new { @event = kind, data });
static string Output(string text) => Record("output", new { text });
static void Verify(string expected, params string[] chunks)
{
    var doc = LogReader.Parse("\ufeff" + string.Join("\r\n", chunks.Select(Output)));
    Check(doc.IsSaruTerm && doc.InvalidCount == 0 && doc.Count == chunks.Length, "Metadata");
    Check(!doc.HasPendingLine && doc.Panes.Count == 0 && doc.NormalText == doc.Text, "Legacy transcript changed");
    Check(doc.Text.ReplaceLineEndings("\n") == expected, $"Expected {expected}, got {doc.Text}");
}

Verify("$ ls\n日本語\n$ exit\nlogout\n終了\n",
    "\x1b[2J\x1b[H\x1b]0;window", " title\a$ l", "s\r", "\n\x1b[3", "2m日本語\x1b[m\r\n$ ex", "it",
    "\r\n\x1b[3Jlogout\x1b[H\x1b[2J\x1b[K\r\n\x1b[K\r\n", "\r\n終了\r\n");
Verify("before\nafter", "before\x1b[2Jafter");
Verify("answer", "\x1b]52;c;payload\x1b", "\\\x1b]8;;https://example.org/\x1b\\answer\x1b]8;;\a");
Verify("cat\n100%\nabc\n\nxyz", "caX\b", "t\r\n1%\r100%\x1b[K\r\nabc!\x1b[D\x1b[P\n\nxyz");
Verify("a\tb\n😀", "a\tb\r\n😀");
Verify("one\ntwo", "\x1b(Bone\n\x1b[?25ltwo\x1b[?25h");

var mixed = LogReader.Parse("\n{bad}\nnull\n" + Output("OK") + "\n" +
    """{"event":"input","data":{"key":"enter","line":"not echoed"}}""" + "\n" +
    """{"event":"output","data":{"text":42}}""" + "\n" + Output("!") + "\n{");
Check(mixed is { Count: 6, InvalidCount: 2, HasPendingLine: true, Text: "OK!" }, "Malformed/partial input or duplicate echo");
Check(LogReader.Parse("{\r\n") is { Count: 1, InvalidCount: 1, HasPendingLine: false }, "Terminated invalid line");
Check(!LogReader.Parse("42\n{}\n").IsSaruTerm && LogReader.Parse("").Count == 0, "Generic/empty JSONL");
VerifyIntervals();
VerifyBoundaries();
VerifyPaneMetadata();
TmuxInferenceTests.Run();
if (args is ["--tmux", string tmuxFile])
{
    VerifyTmuxSample(LogReader.Parse(File.ReadAllText(tmuxFile)));
    Console.WriteLine("tmux sample OK: 52 records, normal and full transcripts, 5 panes on 2 servers.");
}
else if (args is [string file] && file != "--tmux")
{
    var sample = LogReader.Parse(File.ReadAllText(file));
    Check(sample is { Count: 38, InvalidCount: 0, IsSaruTerm: true, HasPendingLine: false, Panes.Count: 0 } &&
          sample.Text == sample.NormalText, "Unexpected sample metadata");
    var rows = sample.Text.ReplaceLineEndings("\n").TrimEnd().Split('\n');
    Check(rows.Length == 7 && rows[1] == "$ ls" && rows[2].Contains("miniconda3") && rows[4] == "$ exit" &&
          rows[5] == "logout" && rows[6].Contains("コード 0") && !sample.Text.Contains('\x1b'), "Unexpected sample output");
    Console.WriteLine("Sample OK: 38 records, 7 transcript lines.");
}
else if (args.Length > 0) throw new ArgumentException("LogSmoke [sample.jsonl | --tmux tmux.jsonl]");
Console.WriteLine("Log OK: ANSI, edits, Japanese, partial lines, intervals, reconnects, native and estimated tmux panes.");

static void VerifyIntervals()
{
    // A live file can end mid-record while the interval is still open.
    var live = string.Join("\n",
        Record("output", new { text = "A", tmuxInterval = 7 }),
        Record("tmux.attach", new { serverId = "s", sessionId = "$0", intervalId = 7, sessionName = "run" }),
        Output("B"),
        Record("output", new { text = "C", tmuxInterval = 8 }),
        Record("output", new { text = "D", tmuxInterval = 7 }),
        Record("input", new { key = "enter", line = "never append" }),
        Record("mcp", new { tool = "saruterm_send", ok = true }),
        Record("tmux.output", new { serverId = "s", sessionId = "$0", pane = "%2", text = "測" }),
        Record("tmux.output", new { serverId = "s", sessionId = "$0", pane = "%2", text = "定" }));
    var pending = LogReader.Parse(live[..^2]);
    Check(pending is { HasPendingLine: true, Count: 8, InvalidCount: 0, Text: "ABCD", NormalText: "ABC" }
        && pending.Panes.Single().Text == "測", "Incomplete tmux record or interval filtering");
    var complete = LogReader.Parse(live);
    Check(complete is { HasPendingLine: false, Count: 9, InvalidCount: 0, Text: "ABCD", NormalText: "ABC" }
        && complete.Panes.Single().Text == "測定", "Completed record without a trailing newline");
}

static void VerifyBoundaries()
{
    foreach (string boundary in new[] { "tmux.detach", "recording.pause", "session.close" })
    {
        var rows = new List<string>
        {
            Record("tmux.attach", new { serverId = "s", sessionId = "$0", intervalId = 1, sessionName = "old" }),
            Record("tmux.output", new { serverId = "s", sessionId = "$0", pane = "%1", text = "first\n\x1b]unfinished" }),
            boundary == "tmux.detach"
                ? Record(boundary, new { serverId = "s", sessionId = "$0", intervalId = 1, reason = "switch" })
                : Record(boundary, new { })
        };
        if (boundary == "recording.pause") rows.Add(Record("recording.resume", new { }));
        rows.Add(Record("output", new { text = "outside", tmuxInterval = 1 }));
        rows.Add(Record("tmux.attach", new { serverId = "s", sessionId = "$1", intervalId = 2, sessionName = "new" }));
        rows.Add(Record("tmux.output", new { serverId = "s", sessionId = "$1", pane = "%1", text = "second" }));
        var doc = LogReader.Parse(string.Join("\n", rows));
        var pane = doc.Panes.Single();
        Check(!pane.IsClosed && pane.Text.StartsWith("first\n".ReplaceLineEndings(), StringComparison.Ordinal)
              && pane.Text.EndsWith("second", StringComparison.Ordinal), $"{boundary}: history or ANSI state");
        Check(doc.NormalText.Contains("outside") && doc.Text.Contains("outside"), $"{boundary}: stale interval");
        if (boundary == "recording.pause") Check(doc.Text.Contains("[記録を一時停止]"), "Pause marker");
    }
}

static void VerifyPaneMetadata()
{
    const string prefix = """
        {"event":"tmux.attach","data":{"serverId":"a","sessionId":"$0","intervalId":1,"sessionName":"old"}}
        {"time":"2027-01-01T10:00:01Z","event":"tmux.output","data":{"serverId":"a","sessionId":"$0","windowId":null,"pane":"%9","text":"\u001b[3"}}
        {"event":"tmux.output","data":{"serverId":"a","sessionId":"$0","pane":"%1","text":"other"}}
        {"time":"2027-01-01T10:00:00Z","event":"tmux.output","data":{"serverId":"a","sessionId":"$0","windowId":null,"pane":"%9","text":"2m中"}}
        """;
    var provisional = LogReader.Parse(prefix);
    Check(provisional.Panes.Count == 2 && provisional.Panes[0] is
        { PaneId: "%9", WindowId: "", WindowName: "", Title: "", Command: "", Text: "中" }
        && provisional.Panes[1].Text == "other", "Output before metadata, order or independent ANSI state");

    var doc = LogReader.Parse(prefix + "\n" + """
        {"event":"tmux.window.open","data":{"serverId":"a","sessionId":"$0","windowId":"@1","windowName":"win"}}
        {"event":"tmux.pane.update","data":{"serverId":"a","sessionId":"$0","windowId":"@1","pane":"%9","title":"first","command":"bash"}}
        {"event":"tmux.pane.open","data":{"serverId":"a","sessionId":"$0","windowId":"@1","pane":"%1","title":"other","command":"top"}}
        {"event":"tmux.pane.select","data":{"serverId":"a","sessionId":"$0","windowId":"@1","pane":"%1"}}
        {"event":"tmux.window.open","data":{"serverId":"a","sessionId":"$0","windowId":"@2","windowName":"work"}}
        {"event":"tmux.pane.update","data":{"serverId":"a","sessionId":"$0","windowId":"@2","pane":"%9","title":"new","command":"vim"}}
        {"event":"tmux.output","data":{"serverId":"a","sessionId":"$0","windowId":"@1","pane":"%9","text":"身"}}
        {"event":"tmux.window.close","data":{"serverId":"a","sessionId":"$0","windowId":"@1"}}
        {"event":"tmux.session.update","data":{"serverId":"a","sessionId":"$0","sessionName":"renamed"}}
        {"event":"tmux.window.update","data":{"serverId":"a","sessionId":"$0","windowId":"@2","windowName":"edit"}}
        {"event":"tmux.detach","data":{"serverId":"a","sessionId":"$0","intervalId":1,"reason":"detached"}}
        {"event":"tmux.attach","data":{"serverId":"b","sessionId":"$0","intervalId":2,"sessionName":"reused"}}
        {"event":"tmux.output","data":{"serverId":"b","sessionId":"$0","windowId":"@2","pane":"%9","text":"separate"}}
        {"event":"tmux.pane.close","data":{"serverId":"b","sessionId":"$0","windowId":"@2","pane":"%9"}}
        """);
    Check(doc is { Panes.Count: 3, Text: "", NormalText: "", InvalidCount: 0, IsSaruTerm: true }, "tmux only");
    Check(doc.Panes[0] is { ServerId: "a", PaneId: "%9", SessionId: "$0", SessionName: "renamed", WindowId: "@2",
        WindowName: "edit", Title: "new", Command: "vim", IsClosed: false, Text: "中身" }, "Moved or renamed pane");
    Check(doc.Panes[1] is { PaneId: "%1", Text: "other", IsClosed: true }, "Window close should retain its pane");
    Check(doc.Panes[2] is { ServerId: "b", PaneId: "%9", Text: "separate", IsClosed: true }, "Reused ID on another server");
}

static void VerifyTmuxSample(LogDocument doc)
{
    Check(doc is { Count: 52, InvalidCount: 0, HasPendingLine: false, IsSaruTerm: true, Panes.Count: 5 }, "tmux sample metadata");
    const string start = "通常端末 開始\n$ tmux attach -t lab\n";
    Check(doc.NormalText.ReplaceLineEndings("\n") == start + "通常端末 再接続前\n通常端末 別サーバーへ\n通常端末 終了\n",
        "tmux normal terminal");
    Check(doc.Text.ReplaceLineEndings("\n") == start + "RAW-1 4 ペイン\n通常端末 再接続前\nRAW-2 再描画\n" +
        "通常端末 別サーバーへ\nRAW-3 別サーバー\n通常端末 終了\n", "tmux full terminal");
    var expected = new[]
    {
        ("s120-100000", "%0", "build", "build 成功\nbuild 再開\n"),
        ("s120-100000", "%1", "server", "server 200 OK\nserver 204\n"),
        ("s120-100000", "%2", "experiment", "experiment 測定 1\nexperiment 移動後\n"),
        ("s120-100000", "%3", "watch", "watch 90%\n"),
        ("s245-200000", "%0", "deploy", "deploy 完了\n")
    };
    for (int i = 0; i < expected.Length; i++)
    {
        var pane = doc.Panes[i];
        Check((pane.ServerId, pane.PaneId, pane.Title, pane.Text.ReplaceLineEndings("\n")) == expected[i],
            $"Unexpected ID, name or transcript for {expected[i].Item3}");
    }
    Check(doc.Panes[0] is { SessionId: "$1", SessionName: "lab-alt", WindowName: "services", IsClosed: false },
        "Reattached pane metadata");
    Check(doc.Panes[2] is { WindowId: "@1", WindowName: "analysis", Command: "analyze", IsClosed: true },
        "Closed pane metadata");
}
