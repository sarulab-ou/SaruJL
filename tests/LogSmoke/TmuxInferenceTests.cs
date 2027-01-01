using System.IO;
using System.Text;
using System.Text.Json;
using SaruJL;

internal static class TmuxInferenceTests
{
    private const string Enter = "\x1b[?1049h", Leave = "\x1b[?1049l";
    private const string Status = "\x1b[6;1H[work] 0:sh*";
    private static readonly string Start = Record("shell.start", new { cols = 41, rows = 6 });

    private static string Record(string kind, object data) => JsonSerializer.Serialize(new { @event = kind, data });
    private static string Output(string text) => Record("output", new { text });
    private static LogDocument Parse(params string[] events) => LogReader.Parse(string.Join('\n', events));

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidDataException($"Estimated tmux panes: {description}");
    }

    private static void Expect(LogDocument doc, params string[] panes)
    {
        Check(doc.IsSaruTerm && doc.InvalidCount == 0 && doc.Panes.All(p => p.IsEstimated), "metadata");
        var actual = doc.Panes.Select(p => p.Text.ReplaceLineEndings("\n"));
        Check(actual.SequenceEqual(panes), $"expected [{string.Join(" / ", panes)}], got [{string.Join(" / ", actual)}]");
    }

    private static string Split(string[] left, string[] right, bool status = true)
    {
        var frame = new StringBuilder("\x1b[2J");
        for (int i = 0; i < (status ? 5 : 6); i++)
            frame.Append($"\x1b[{i + 1};1H{left.ElementAtOrDefault(i)}\x1b[{i + 1};21H│{right.ElementAtOrDefault(i)}");
        if (status) frame.Append(Status);
        return frame.ToString();
    }

    public static void Run()
    {
        var frame = Split(["前", "$"], ["one", "one"]);
        var live = Parse(Start, Output("before\r\n\x1b[?10"), Output("49h" + frame),
            Output("\x1b[2;2H e"), Output("\x1b[2;4Hcho 測定\x1b[3;1H測定\x1b[4;1H$"));
        Expect(live, "前\n$ echo 測定\n測定\n$", "one\none");
        Check(live.NormalText == "before\r\n" && live.Text.Contains("│"), "open screen and independent whole view");

        var inline = Output("before" + Enter + frame + Leave + "after");
        var closed = Parse(Start, inline);
        Expect(closed, "前\n$", "one\none");
        Check(closed.NormalText == "beforeafter", "shell text in the same record as screen switches");
        var repeated = Parse(Start, inline, inline);
        Expect(repeated, "前\n$", "one\none", "前\n$", "one\none");
        Check(repeated.Panes[2].Title != repeated.Panes[0].Title &&
              repeated.Panes.Select(p => p.PaneId).Distinct().Count() == 4, "independent attachments");
        Check(Parse(Start, Output(Enter + frame), Record("recording.pause", new { }), Output("outside"))
            .NormalText.ReplaceLineEndings("\n") == "[記録を一時停止]\noutside", "pause boundary");

        // A later native record wins. An incomplete or malformed one cannot suppress detection.
        var native = Parse(Start, inline, Record("tmux.output", new { serverId = "s", pane = "%3", text = "direct" }));
        Check(native.Panes is [{ IsEstimated: false, Text: "direct" }] && native.NormalText == native.Text,
            "native record must win without filtering unmarked output");
        Expect(Parse(Start, Record("tmux.pane.open", new { serverId = "s", pane = "%5" }), inline), "前\n$", "one\none");
        var incomplete = Parse(Start, inline, "{\"event\":\"tmux.output\",\"data\":");
        Check(incomplete.HasPendingLine && incomplete.Panes.Count == 2, "partial native record");
        Check(Parse(Start, inline, Record("tmux.output", new { text = "missing IDs" })) is
            { InvalidCount: 1, Panes.Count: 2 }, "invalid native record");

        // A normal table, one alternate-screen divider without a tmux status,
        // and escape-like text inside a control string must not cause tabs.
        foreach (var text in new[] { frame, Enter + Split(["table"], ["cell"], false) + Leave,
            Enter + "a │ b" + Status + Leave, "\x1b]0;" + Enter + frame + "\a" })
        {
            var plain = Parse(Start, Output(text), Output("ordinary"));
            Check(plain.Panes.Count == 0 && plain.NormalText == plain.Text, "false positive");
        }
        Check(Parse(Record("shell.start", new { cols = int.MaxValue, rows = 4096 }), inline).Panes.Count == 0,
            "unreasonable dimensions");
        Expect(Parse(Start, Output(Enter + Split(["a"], ["b"], false)), Output("\x1b[2;1Hc"), Output(Leave)), "a\nc", "b");

        // Japanese cell widths, T-junctions and a later resize. The left pane
        // is split vertically while the right pane spans the full height.
        string mixed = "\x1b[H日本語    │R\x1b[2;11H│\x1b[3;1H──────────┤\x1b[4;1HL\x1b[4;11H│\x1b[5;11H│" + Status;
        var three = Parse(Start, Output(Enter), Record("resize", new { cols = 21, rows = 6 }), Output(mixed + Leave));
        Expect(three, "日本語", "R", "L");
        Check(three.Panes.Select(p => p.Title).SequenceEqual(["左上", "右", "左下"]), "initial position labels");

        var first = Split(["a", "b", "c"], ["x", "y", "z"]);
        var swap = Split(["x", "y", "z", "z"], ["a", "b", "c", "d"]);
        Expect(Parse(Start, Output(Enter + first), Output(swap), Output(swap + Leave)), "a\nb\nc\nd", "x\ny\nz\nz");
        Expect(Parse(Start, Output(Enter + Split(["a", "b", "c"], ["$"])),
            Output(Split(["$"], ["a", "b", "c", "d"]) + Leave)), "a\nb\nc\nd", "$");
        var zoom = "\x1b[2J\x1b[Ha\r\nb\r\nc\r\nd" + Status + "Z";
        Expect(Parse(Start, Output(Enter + first), Output(zoom), Output(swap + Leave)), "a\nb\nc\nd", "x\ny\nz\nz");

        // A steady stream of small gaps must still sample the intermediate scrolls.
        var fast = new List<string> { Start, Output(Enter) };
        for (int i = 0; i < 10; i++)
        {
            var time = DateTimeOffset.UnixEpoch.AddMilliseconds(4 * i);
            var text = Split([$"L{i}", $"L{i + 1}", $"L{i + 2}"], ["R"]);
            fast.Add(JsonSerializer.Serialize(new { time, @event = "output", data = new { text } }));
        }
        fast.Add(Output(Leave));
        // The first two writes can coalesce. All rows visible from the second must survive.
        var history = Parse(fast.ToArray()).Panes[0].Text.ReplaceLineEndings("\n");
        Check(history.EndsWith(string.Join('\n', Enumerable.Range(1, 11).Select(i => $"L{i}")), StringComparison.Ordinal),
            "continuous output was reduced to a single frame");
    }
}
