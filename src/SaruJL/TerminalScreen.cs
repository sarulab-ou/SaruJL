using System.Globalization;
using System.Text;

namespace SaruJL;

// Replay the visible cells of the alternate screen. The normal screen is already
// handled by SaruTermTranscript. No terminal replies, clipboard or title actions.
internal sealed class TerminalScreen
{
    private enum State { Text, Escape, Intermediate, Csi, ControlString, StringEscape }
    private State state;
    private readonly int[] args = new int[16];
    private int last;
    private bool dec, ignore;
    private char intermediate, high;

    // Zero is an empty cell, -1 the second column of a wide character.
    private readonly record struct Cell(int Code, string? Marks = null);
    private Cell[]?[] lines = [];
    private int x, y, savedX, savedY, top, bottom;
    private bool wrap, pendingWrap, origin, g0, g1, shift;

    public int Cols { get; private set; }
    public int Rows => lines.Length;
    public bool IsAlternate { get; private set; }
    public long Revision { get; private set; }

    public TerminalScreen(int cols, int rows) => Resize(cols, rows);

    public void Resize(int cols, int rows)
    {
        if (cols == Cols && rows == Rows) return;
        ArgumentOutOfRangeException.ThrowIfLessThan(cols, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        Array.Resize(ref lines, rows);
        for (int i = 0; i < rows; i++)
        {
            if (lines[i] is not { } line || cols == Cols) continue;
            SplitWide(line, cols);
            Array.Resize(ref line, cols);
            lines[i] = line;
        }
        Cols = cols;
        top = 0;
        bottom = rows - 1;
        Move(x, y);
        Revision++;
    }

    public char At(int column, int row)
    {
        if ((uint)column >= Cols || (uint)row >= Rows || lines[row] is not { } line) return ' ';
        int code = line[column].Code;
        return code is > 0 and <= char.MaxValue ? (char)code : ' ';
    }

    public string Read(int row, int start, int end)
    {
        if ((uint)row >= Rows || lines[row] is not { } line) return "";
        start = Math.Max(0, start);
        end = Math.Min(end, Cols);
        while (end > start && line[end - 1].Code is 0 or ' ') end--;
        if (start >= end) return "";
        var result = new StringBuilder(end - start);
        for (int i = start; i < end; i++)
        {
            var cell = line[i];
            if (cell.Code == -1) continue;
            if (cell.Code > char.MaxValue) result.Append(char.ConvertFromUtf32(cell.Code));
            else result.Append(cell.Code == 0 ? ' ' : (char)cell.Code);
            result.Append(cell.Marks);
        }
        return result.ToString().TrimEnd();
    }

    // Callbacks receive the UTF-16 offset just past the control sequence in this chunk.
    // Keep only parser state between chunks, including inside arbitrarily long OSC/DCS.
    public void Write(string text, Action<int>? onEnter = null, Action<int>? onLeave = null)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (high != 0)
            {
                char first = high;
                high = '\0';
                if (char.IsLowSurrogate(c)) { Print(char.ConvertToUtf32(first, c)); continue; }
                Print(0xfffd);
            }
            if (c is '\x18' or '\x1a') { state = State.Text; continue; }
            if (state is State.ControlString or State.StringEscape)
            {
                if (c is '\a' or '\u009c' || (state == State.StringEscape && c == '\\')) state = State.Text;
                else state = c == '\x1b' ? State.StringEscape : State.ControlString;
                continue;
            }
            if (c == '\x1b') { state = State.Escape; continue; }
            if (c == '\u009b' || (state == State.Escape && c == '['))
            {
                state = State.Csi;
                last = args[0] = 0;
                dec = ignore = false;
                continue;
            }
            if (c is '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f'
                || (state == State.Escape && c is ']' or 'P' or 'X' or '^' or '_'))
            {
                state = State.ControlString;
                continue;
            }
            if (state == State.Csi)
            {
                if (c is >= '@' and <= '~')
                {
                    state = State.Text;
                    if (ignore) continue;
                    if (dec && c is 'h' or 'l')
                    {
                        for (int j = 0; j <= last; j++)
                            SetMode(args[j], c == 'h', i + 1, onEnter, onLeave);
                    }
                    else if (!dec && IsAlternate) Control(c);
                }
                else if (char.IsAsciiDigit(c)) args[last] = Math.Min(1_000_000, args[last] * 10 + c - '0');
                else if (c == ';' && last < args.Length - 1) args[++last] = 0;
                else if (c == '?' && last == 0 && args[0] == 0) dec = true;
                else ignore = true;
                continue;
            }
            if (state is State.Escape or State.Intermediate)
            {
                if (c is >= ' ' and <= '/') { intermediate = c; state = State.Intermediate; continue; }
                if (state == State.Intermediate)
                {
                    if (intermediate == '(') g0 = c == '0';
                    if (intermediate == ')') g1 = c == '0';
                }
                else if (c == 'c') SetMode(1049, false, i + 1, onEnter, onLeave);
                else if (IsAlternate)
                {
                    switch (c)
                    {
                        case '7': (savedX, savedY) = (x, y); break;
                        case '8': Move(savedX, savedY); break;
                        case 'D': Index(); break;
                        case 'E': x = 0; Index(); break;
                        case 'M': Index(reverse: true); break;
                    }
                }
                state = State.Text;
                continue;
            }
            if (!IsAlternate) continue;
            switch (c)
            {
                case '\r': Move(0, y); break;
                case '\n' or '\v' or '\f': Index(); break;
                case '\b': Move(x - 1, y); break;
                case '\t': Move((x / 8 + 1) * 8, y); break;
                case '\x0e': shift = true; break;
                case '\x0f': shift = false; break;
                default:
                    if (char.IsControl(c)) break;
                    if (char.IsHighSurrogate(c)) high = c;
                    else Print(char.IsLowSurrogate(c) ? 0xfffd : c);
                    break;
            }
        }
    }

    private void SetMode(int mode, bool enabled, int offset, Action<int>? enter, Action<int>? leave)
    {
        switch (mode)
        {
            case 47 or 1047 or 1049 when IsAlternate != enabled:
                if (!enabled) leave?.Invoke(offset);
                IsAlternate = enabled;
                Array.Clear(lines);
                top = savedX = savedY = 0;
                bottom = Rows - 1;
                origin = shift = g0 = g1 = false;
                wrap = true;
                Move(0, 0);
                Revision++;
                if (enabled) enter?.Invoke(offset);
                break;
            case 6: origin = enabled; Move(0, origin ? top : 0); break;
            case 7: wrap = enabled; pendingWrap = false; break;
            case 1048:
                if (enabled) (savedX, savedY) = (x, y);
                else Move(savedX, savedY);
                break;
        }
    }

    private void Move(int column, int row)
    {
        x = Math.Clamp(column, 0, Cols - 1);
        y = Math.Clamp(row, origin ? top : 0, origin ? bottom : Rows - 1);
        pendingWrap = false;
    }

    private void Control(char code)
    {
        int first = args[0], n = Math.Max(1, first), second = last == 0 ? 0 : args[1];
        switch (code)
        {
            case 'H' or 'f': Move(second - 1, n - 1 + (origin ? top : 0)); break;
            case 'G' or '\x60': Move(n - 1, y); break;
            case 'd': Move(x, n - 1 + (origin ? top : 0)); break;
            case 'A' or 'F': Move(code == 'F' ? 0 : x, Math.Max(y >= top ? top : 0, y - n)); break;
            case 'B' or 'E' or 'e': Move(code == 'E' ? 0 : x, Math.Min(y <= bottom ? bottom : Rows - 1, y + n)); break;
            case 'C' or 'a': Move(x + n, y); break;
            case 'D': Move(x - n, y); break;
            case 's': (savedX, savedY) = (x, y); break;
            case 'u': Move(savedX, savedY); break;
            case 'r':
                int end = second == 0 ? Rows : second;
                if (n < end && end <= Rows) { top = n - 1; bottom = end - 1; Move(0, origin ? top : 0); }
                break;
            case 'J' or 'K' when first <= 2:
                Erase(first == 0 ? x : 0, first == 1 ? x + 1 : Cols);
                if (code == 'J')
                {
                    if (first != 0) Array.Clear(lines, 0, y);
                    if (first != 1) Array.Clear(lines, y + 1, Rows - y - 1);
                }
                break;
            case 'X': Erase(x, Math.Min(Cols, x + n)); break;
            case 'P' or '@': ShiftCells(Math.Min(n, Cols - x), code == '@'); break;
            case 'S' or 'T': Scroll(top, n, code == 'T'); break;
            case 'L' or 'M' when y >= top && y <= bottom:
                Scroll(y, n, code == 'L');
                Move(0, y);
                break;
        }
    }

    private void Index(bool reverse = false)
    {
        if (y == (reverse ? top : bottom)) Scroll(top, 1, reverse);
        else Move(x, y + (reverse ? -1 : 1));
    }

    private void Scroll(int start, int count, bool down)
    {
        count = Math.Min(count, bottom - start + 1);
        int keep = bottom - start + 1 - count;
        int blank = down ? start : start + keep;
        var reuse = count == 1 ? lines[down ? bottom : start] : null;
        Array.Copy(lines, down ? start : start + count, lines, down ? start + count : start, keep);
        Array.Clear(lines, blank, count);
        if (reuse != null) { Array.Clear(reuse); lines[blank] = reuse; }
        pendingWrap = false;
        Revision++;
    }

    // Avoid leaving one half of a character when a boundary falls inside it.
    private static void SplitWide(Cell[] row, int column)
    {
        if (column > 0 && column < row.Length && row[column].Code == -1)
            row[column - 1] = row[column] = default;
    }

    private void Erase(int start, int end)
    {
        if (lines[y] is { } row)
        {
            SplitWide(row, start);
            SplitWide(row, end);
            Array.Clear(row, start, end - start);
        }
        pendingWrap = false;
        Revision++;
    }

    private void ShiftCells(int count, bool insert)
    {
        if (lines[y] is not { } row) return;
        SplitWide(row, x);
        SplitWide(row, insert ? Cols - count : x + count);
        Array.Copy(row, insert ? x : x + count, row, insert ? x + count : x, Cols - x - count);
        Array.Clear(row, insert ? x : Cols - count, count);
        pendingWrap = false;
        Revision++;
    }

    private void Print(int code)
    {
        if ((shift ? g1 : g0) && code is >= 'j' and <= 'x')
            code = "┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│"[code - 'j'];
        if (code >= 0x300 && Rune.GetUnicodeCategory(new Rune(code)) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            int column = pendingWrap ? x : x - 1;
            if (column < 0 || lines[y] is not { } row) return;
            if (row[column].Code == -1 && column > 0) column--;
            var cell = row[column];
            if (cell.Marks is { Length: >= 32 }) return;
            row[column] = cell with { Marks = cell.Marks + char.ConvertFromUtf32(code) };
            Revision++;
            return;
        }
        bool wide = Cols > 1 && IsWide(code);
        if (pendingWrap || (wide && x == Cols - 1))
        {
            if (!wrap) return;
            x = 0;
            Index();
        }
        var line = lines[y] ??= new Cell[Cols];
        SplitWide(line, x);
        SplitWide(line, x + (wide ? 2 : 1));
        line[x++] = new Cell(code);
        if (wide) line[x++] = new Cell(-1);
        if (x == Cols) { x--; pendingWrap = wrap; }
        Revision++;
    }

    // CJK and common emoji occupy two columns. Box-drawing and halfwidth kana
    // stay narrow, matching the default terminal used for SaruTerm recordings.
    private static bool IsWide(int c) => c is >= 0x1100 and <= 0x115f or 0x2329 or 0x232a
        or >= 0x2e80 and <= 0xa4cf and not 0x303f or >= 0xac00 and <= 0xd7a3
        or >= 0xf900 and <= 0xfaff or >= 0xfe10 and <= 0xfe19 or >= 0xfe30 and <= 0xfe6f
        or >= 0xff01 and <= 0xff60 or >= 0xffe0 and <= 0xffe6 or >= 0x1f300 and <= 0x1faff
        or >= 0x20000 and <= 0x3fffd;
}
