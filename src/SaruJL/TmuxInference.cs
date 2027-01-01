using System.Text.Json;

namespace SaruJL;

// A local fallback for logs without tmux.output. Replay in file order, using
// time only to group fragments from a single repaint. Never send terminal input.
internal sealed class TmuxInference
{
    private TerminalScreen? screen;
    private SaruTermTranscript? normal;
    private int mark, sectionStart;
    private DateTimeOffset? batchStart;
    private int chunks;
    private long revision = -1;
    private readonly Queue<TmuxFrame?> frames = new();
    private readonly List<PaneHistory> panes = [];
    private PaneHistory[] active = [];
    private TmuxFrame? previous;
    private int generated;
    private bool stopped;

    // If a log exceeds the inference budget, leave the original transcript intact.
    public bool HasPanes => !stopped && panes.Count != 0;
    public string NormalText => normal?.ToString() ?? "";

    public void Start(JsonElement data)
    {
        End();
        Resize(data);
    }

    public void Resize(JsonElement data)
    {
        static int Size(JsonElement data, string key) =>
            data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int size) ? size : 0;

        int width = Size(data, "cols"), height = Size(data, "rows");
        if (width is < 9 or > 1024 || height is < 3 or > 512 || width * height > 262144)
        {
            End();
            return;
        }
        if (stopped) return;
        if (screen == null) screen = new(width, height);
        else
        {
            Capture();
            screen.Resize(width, height);
        }
    }

    public void Write(string text, JsonElement item, SaruTermTranscript full)
    {
        if (stopped) return;
        if (screen == null)
        {
            normal?.Write(text);
            return;
        }

        DateTimeOffset? time = item.TryGetProperty("time", out var field) && field.ValueKind == JsonValueKind.String
            && field.TryGetDateTimeOffset(out var stamp) ? stamp : null;
        // Bound the batch even if the clock stands still or output never pauses.
        if (batchStart == null || time == null || chunks >= 8 ||
            (time.Value - batchStart.Value).TotalMilliseconds is < 0 or >= 6)
        {
            Capture();
            batchStart = time;
            chunks = 0;
        }
        chunks++;

        // Delimit at the exact escape sequence, not at a JSON record boundary.
        // A shell prompt and both screen switches can all be in the same record.
        int offset = 0;
        screen.Write(text, onEnter: end =>
        {
            normal ??= full.Fork();
            normal.Write(text[offset..end]);
            offset = end;
            mark = normal.Mark();
            sectionStart = panes.Count;
            revision = -1;
        }, onLeave: end =>
        {
            if (panes.Count == sectionStart) normal?.Write(text[offset..end]);
            offset = end;
            FinishSection();
        });
        if (!screen.IsAlternate || panes.Count == sectionStart) normal?.Write(text[offset..]);
    }

    public void Pause()
    {
        var old = screen;
        End();
        normal?.Pause();
        if (old != null && !stopped) screen = new(old.Cols, old.Rows);
    }

    public void End()
    {
        if (screen?.IsAlternate == true) FinishSection();
        screen = null;
        batchStart = null;
    }

    private void FinishSection()
    {
        Capture();
        while (frames.Count > 0) ProcessFrame();
        if (panes.Count > sectionStart) normal?.DiscardAfter(mark);
        active = [];
        previous = null;
    }

    private void Capture()
    {
        if (stopped || screen == null || !screen.IsAlternate || revision == screen.Revision) return;
        revision = screen.Revision;
        frames.Enqueue(TmuxFrame.Capture(screen));
        if (frames.Count >= 3) ProcessFrame();
    }

    private PaneHistory? Identify(string[] lines)
    {
        PaneHistory? found = null;
        foreach (var pane in active)
        {
            if (!pane.Matches(lines)) continue;
            if (found != null) return null;
            found = pane;
        }
        return found;
    }

    // A common prompt alone cannot establish identity across a swap or zoom.
    // Only accept a unique correspondence in both directions.
    private PaneHistory?[] Map(TmuxFrame frame)
    {
        var result = frame.Lines.Select(Identify).ToArray();
        foreach (var pane in active)
        {
            if (Array.IndexOf(result, pane) == Array.LastIndexOf(result, pane)) continue;
            for (int i = 0; i < result.Length; i++)
                if (result[i] == pane) result[i] = null;
        }
        return result;
    }

    private void ProcessFrame()
    {
        var frame = frames.Dequeue();
        if (stopped) return;
        if (frame == null || frame.Zoomed)
        {
            if (frame != null && Identify(frame.Lines[0]) is { } zoomed)
                Append(zoomed, frame.Lines[0]);
            previous = null;
            return;
        }

        bool same = previous != null && previous.SameLayout(frame);
        if (!same && !frame.HasStatus && !(frames.TryPeek(out var next) && next != null && next.SameLayout(frame)))
            return;

        var mapping = Map(frame);
        if (active.Length != 0 && mapping.Contains(null) &&
            (!same || Enumerable.Range(0, active.Length).Any(i => active[i].Discontinuous(frame.Lines[i]))))
        {
            // Skip a partially drawn screen if the next one or two frames
            // restore an unambiguous match to the preceding histories.
            foreach (var future in frames)
            {
                if (future == null || !future.SameLayout(frame)) break;
                if (!Map(future).Contains(null)) return;
            }
        }
        if (same && mapping.Contains(null))
        {
            // For a swap, a quiet pane may have only a prompt. Preserve strong
            // matches, then keep undisturbed positions or the sole remaining pane.
            for (int i = 0; i < active.Length; i++)
                if (mapping[i] == null && !mapping.Contains(active[i])) mapping[i] = active[i];
            if (mapping.Count(pane => pane == null) == 1)
                mapping[Array.IndexOf(mapping, null)] = active.Single(pane => !mapping.Contains(pane));
        }
        if (panes.Count + mapping.Count(pane => pane == null) > 128)
        {
            stopped = true;
            return;
        }
        var ordered = new PaneHistory[mapping.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            if (mapping[i] == null)
            {
                string position = frame.Areas[i].Position(frame.Cols, frame.Rows);
                panes.Add(new(position));
                ordered[i] = panes[^1];
            }
            else ordered[i] = mapping[i]!;
            Append(ordered[i], frame.Lines[i]);
            if (stopped) return;
        }
        active = ordered;
        previous = frame;
    }

    private void Append(PaneHistory pane, string[] lines)
    {
        // Repainting can amplify a small amount of input into many rows.
        generated += pane.Append(lines);
        if (generated > 32 * 1024 * 1024) stopped = true;
    }

    public IReadOnlyList<TmuxPane> BuildPanes()
    {
        Dictionary<string, int> counts = [];
        return panes.Select((pane, index) =>
        {
            int number = counts[pane.Position] = counts.GetValueOrDefault(pane.Position) + 1;
            string title = number == 1 ? pane.Position : $"{pane.Position} {number}";
            return new TmuxPane("estimated", $"screen-{index}", "", "", "", "", title, "",
                pane.Text, IsClosed: false, IsEstimated: true);
        }).ToArray();
    }
}
