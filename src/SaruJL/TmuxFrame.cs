using System.Text.RegularExpressions;

namespace SaruJL;

// All coordinates are display cells. A Japanese character may occupy two cells.
internal readonly record struct PaneBounds(int Left, int Top, int Right, int Bottom)
{
    public string Position(int cols, int rows)
    {
        string horizontal = (Left == 0, Right == cols) switch
        {
            (true, true) => "", (true, false) => "左", (false, true) => "右", _ => "中央"
        };
        string vertical = (Top == 0, Bottom == rows) switch
        {
            (true, true) => "", (true, false) => "上", (false, true) => "下", _ => "中"
        };
        return (horizontal + vertical) switch
        {
            "中" or "中央中" => "中央",
            var name => name
        };
    }
}

internal sealed record TmuxFrame(PaneBounds[] Areas, string[][] Lines, int Cols, int Rows,
    bool HasStatus, bool Zoomed)
{
    public bool SameLayout(TmuxFrame other) => Areas.AsSpan().SequenceEqual(other.Areas);

    // The default tmux status starts with "[session] 0:window". With no status
    // line, require the same divider in successive repaints before committing.
    private static bool Status(string row) => Regex.IsMatch(row, @"^\[[^\]]+\]\s+\d+:");

    public static TmuxFrame? Capture(TerminalScreen screen)
    {
        var status = screen.Read(screen.Rows - 1, 0, screen.Cols);
        int top = 0, rows = screen.Rows;
        if (Status(status)) rows--;
        else if (Status(status = screen.Read(0, 0, screen.Cols))) { top++; rows--; }

        var areas = new List<PaneBounds>();
        if (!Cut(0, 0, screen.Cols, rows)) return null;
        bool hasStatus = rows < screen.Rows;
        bool zoom = areas.Count == 1 && hasStatus && status.Contains("*Z", StringComparison.Ordinal);
        if (areas.Count < 2 && !zoom) return null;
        areas.Sort((a, b) => a.Top != b.Top ? a.Top.CompareTo(b.Top) : a.Left.CompareTo(b.Left));
        var contents = new string[areas.Count][];
        for (int i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            var lines = new List<string>();
            for (int y = area.Top; y < area.Bottom; y++)
            {
                var line = screen.Read(y + top, area.Left, area.Right);
                if (line.Length == 0) continue;
                while (lines.Count < y - area.Top) lines.Add("");
                lines.Add(line);
            }
            contents[i] = lines.ToArray();
        }
        return new(areas.ToArray(), contents, screen.Cols, rows, hasStatus, zoom);

        // Each tmux split crosses the whole parent rectangle. Recurse on each
        // side so that a T-junction, for example, produces three separate panes.
        bool Cut(int left, int upper, int right, int bottom)
        {
            if (areas.Count >= 32) return false;
            for (int x = left + 4; x < right - 4; x++)
            {
                int y = upper;
                while (y < bottom && "│┃║┼╋╬┬┴├┤╦╩╠╣".Contains(screen.At(x, y + top))) y++;
                if (y == bottom) return Cut(left, upper, x, bottom) && Cut(x + 1, upper, right, bottom);
            }
            for (int y = upper + 2; y < bottom - 2; y++)
            {
                int x = left;
                while (x < right && "─━═┼╋╬┬┴├┤╦╩╠╣".Contains(screen.At(x, y + top))) x++;
                if (x == right) return Cut(left, upper, right, y) && Cut(left, y + 1, right, bottom);
            }
            areas.Add(new(left, upper, right, bottom));
            return true;
        }
    }
}
