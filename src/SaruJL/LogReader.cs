using System.IO;
using System.Text;
using System.Text.Json;

namespace SaruJL;

internal sealed record LogDocument(string Text, bool IsSaruTerm, int Count, int InvalidCount);

internal static class LogReader
{
    public static LogDocument Parse(string text)
    {
        var terminal = new SaruTermTranscript();
        int count = 0, invalid = 0;
        bool recognized = false;

        using var reader = new StringReader(text);
        while (reader.ReadLine() is string line)
        {
            if (count == 0) line = line.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line)) continue;
            count++;
            try
            {
                using var json = JsonDocument.Parse(line);
                var item = json.RootElement;
                string? kind = StringField(item, "event");
                if (kind == null) continue;
                item.TryGetProperty("data", out var data);
                switch (kind)
                {
                    case "output":
                        if (StringField(data, "text") is string output)
                        {
                            recognized = true;
                            terminal.Write(output);
                        }
                        else invalid++;
                        break;
                    case "shell.start" or "shell.exit":
                        recognized = true;
                        break;
                    case "session.start":
                        recognized |= StringField(data, "shell") != null;
                        break;
                    case "recording.pause":
                        terminal.Pause();
                        break;
                    // input.line is the cursor line at Enter, often already in output.
                    // Never synthesize keystrokes or duplicate the terminal echo.
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // A truncated final record must not hide the rest of a live log.
                invalid++;
            }
        }
        return new(terminal.ToString(), recognized, count, invalid);
    }

    private static string? StringField(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

// A transcript, not a screen buffer. Keep completed lines even across a clear.
// Only the current line can be edited by the terminal's redraw sequences.
internal sealed class SaruTermTranscript
{
    private enum State { Text, Esc, Intermediate, Csi, ControlString, StringEsc }
    private readonly StringBuilder history = new();
    private readonly StringBuilder line = new();
    private State state;
    private int cursor;
    private int parameter;
    private bool hasMoreParameters;
    private bool clearing;

    public void Write(string chunk)
    {
        // Escape sequences and even individual prompt characters can cross records.
        foreach (char c in chunk)
        {
            if (state is State.ControlString or State.StringEsc)
            {
                if (c is '\a' or '\u009c' or '\x18' or '\x1a' || (state == State.StringEsc && c == '\\'))
                    state = State.Text;
                else state = c == '\x1b' ? State.StringEsc : State.ControlString;
                continue;
            }
            if (c == '\x1b') { state = State.Esc; continue; }
            if (c == '\u009b' || (state == State.Esc && c == '['))
            {
                parameter = 0;
                hasMoreParameters = false;
                state = State.Csi;
                continue;
            }
            if (c is '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f'
                || (state == State.Esc && c is ']' or 'P' or 'X' or '^' or '_'))
            {
                state = State.ControlString;
                continue;
            }
            if (state == State.Csi)
            {
                if (c is >= '@' and <= '~') { ApplyControl(c); state = State.Text; }
                else if (c is ';' or ':') hasMoreParameters = true;
                else if (!hasMoreParameters && char.IsAsciiDigit(c))
                    parameter = Math.Min(1_000_000, parameter * 10 + (c - '0'));
                else if (c is '\x18' or '\x1a') state = State.Text;
                continue;
            }
            if (state is State.Esc or State.Intermediate)
            {
                state = c is >= ' ' and <= '/' ? State.Intermediate : State.Text;
                continue;
            }
            switch (c)
            {
                case '\r': cursor = 0; break;
                case '\n':
                    // ConPTY clears the screen with one erase + newline per row.
                    if (!clearing || line.Length != 0) EndLine();
                    break;
                case '\b': MoveLeft(1); break;
                default:
                    if (c != '\t' && char.IsControl(c)) break;
                    clearing = false;
                    if (cursor < line.Length) line[cursor] = c;
                    else line.Append(c);
                    cursor++;
                    break;
            }
        }
    }

    private void ApplyControl(char code)
    {
        int amount = Math.Max(1, parameter);
        switch (code)
        {
            case 'J' when parameter == 2:
                if (line.Length > 0) EndLine();
                clearing = true;
                break;
            case 'K' when parameter == 0: line.Length = cursor; break;
            case 'K' when parameter == 2: line.Clear(); cursor = 0; break;
            case 'D': MoveLeft(amount); break;
            case 'C': cursor = Math.Min(line.Length, cursor + amount); break;
            case 'G': cursor = Math.Min(line.Length, amount - 1); break;
            case 'P': line.Remove(cursor, Math.Min(amount, line.Length - cursor)); break;
        }
    }

    private void MoveLeft(int count)
    {
        cursor = Math.Max(0, cursor - count);
        if (cursor > 0 && char.IsLowSurrogate(line[cursor])) cursor--;
    }

    private void EndLine()
    {
        history.Append(line).AppendLine();
        line.Clear();
        cursor = 0;
    }

    public void Pause()
    {
        if (line.Length != 0) EndLine();
        history.AppendLine("[記録を一時停止]");
        state = State.Text;
    }

    public override string ToString() => history.ToString() + line;
}
