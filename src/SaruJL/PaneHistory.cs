namespace SaruJL;

// A pane's scrollback is a sequence, not a set. Consecutive identical lines
// are valid output. Compare only the history suffix against the screen prefix.
internal sealed class PaneHistory(string position)
{
    public string Position { get; } = position;
    private readonly List<string> lines = [];
    public string Text => string.Join(Environment.NewLine, lines);

    private readonly record struct Overlap(int Count, int Partial, bool Strong);

    private Overlap Find(string[] rows)
    {
        for (int n = Math.Min(lines.Count, rows.Length); n > 0; n--)
        {
            int partial = -1, start = lines.Count - n;
            string? first = null, second = null;
            bool strong = false;
            int i = 0;
            for (; i < n; i++)
            {
                var old = lines[start + i];
                var current = rows[i];
                if (old != current)
                {
                    // The previous prompt may have been edited before the next
                    // command output arrived. A middle row needs stronger evidence.
                    if (partial >= 0 || Math.Min(old.Length, current.Length) == 0 ||
                        (i != n - 1 && (n < 6 || Math.Min(old.Length, current.Length) < 3)) ||
                        !(old.StartsWith(current, StringComparison.Ordinal) || current.StartsWith(old, StringComparison.Ordinal)))
                        break;
                    partial = i;
                }
                else if (current.Length > 0 && current != first && current != second)
                {
                    if (first == null) first = current;
                    else if (second == null) second = current;
                    else strong = true;
                }
            }
            if (i == n) return new(n, partial, strong);
        }
        return new(0, -1, false);
    }

    public bool Matches(string[] rows) => Find(rows).Strong;
    public bool Discontinuous(string[] rows) => lines.Count >= 3 && Find(rows).Count == 0;

    public int Append(string[] rows)
    {
        if (rows.Length == 0) return 0;
        var match = Find(rows);
        int added = 0;
        if (match.Partial >= 0)
        {
            int index = lines.Count - match.Count + match.Partial;
            string complete = rows[match.Partial];
            if (match.Partial == match.Count - 1 || complete.Length > lines[index].Length)
            {
                added += Math.Max(0, complete.Length - lines[index].Length);
                lines[index] = complete;
            }
        }
        for (int i = match.Count; i < rows.Length; i++)
        {
            lines.Add(rows[i]);
            added += rows[i].Length + Environment.NewLine.Length;
        }
        return added;
    }
}
