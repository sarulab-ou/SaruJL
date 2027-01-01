using System.IO;
using System.Text;
using System.Text.Json;

namespace SaruJL;

internal sealed record LogDocument(string Text, bool IsSaruTerm, int Count, int InvalidCount,
    string NormalText, IReadOnlyList<TmuxPane> Panes, bool HasPendingLine);

internal static class LogReader
{
    public static LogDocument Parse(string text)
    {
        var terminal = new SaruTermTranscript();
        SaruTermTranscript? normal = null;
        var tmux = new TmuxLog();
        TmuxInference? inference = new();
        int count = 0, invalid = 0;
        bool recognized = false, pending = false;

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
                            inference?.Write(output, item, terminal);
                            // Both views share a transcript until the first confirmed omission.
                            if (tmux.IsMarked(data)) normal ??= terminal.Fork();
                            else normal?.Write(output);
                            terminal.Write(output);
                        }
                        else invalid++;
                        break;
                    case "shell.start":
                        inference?.Start(data);
                        recognized = true;
                        break;
                    case "resize":
                        inference?.Resize(data);
                        break;
                    case "shell.exit":
                        inference?.End();
                        recognized = true;
                        break;
                    case "session.start":
                        recognized |= StringField(data, "shell") != null;
                        break;
                    case "recording.pause":
                        inference?.Pause();
                        tmux.EndInterval();
                        terminal.Pause();
                        normal?.Pause();
                        break;
                    case "tmux.detach":
                        if (!tmux.Detach(data)) break;
                        terminal.Seal();
                        normal?.Seal();
                        break;
                    case "session.close":
                        inference?.End();
                        tmux.EndInterval();
                        terminal.Seal();
                        normal?.Seal();
                        break;
                    case "tmux.attach" or "tmux.session.update" or "tmux.window.open"
                        or "tmux.window.update" or "tmux.window.close" or "tmux.pane.open"
                        or "tmux.pane.update" or "tmux.pane.close" or "tmux.output":
                        if (tmux.Record(kind, data))
                        {
                            recognized = true;
                            // Even a late native record takes precedence over screen estimates.
                            if (kind == "tmux.output") inference = null;
                        }
                        else invalid++;
                        break;
                    // input.line is the cursor line at Enter, often already in output.
                    // Never synthesize keystrokes or duplicate the terminal echo.
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                if (ex is JsonException && reader.Peek() < 0 && text[^1] is not ('\r' or '\n')
                    && IsIncomplete(line))
                {
                    count--;
                    pending = true;
                    break;
                }
                invalid++;
            }
        }
        var fullText = terminal.ToString();
        inference?.End();
        if (inference is { HasPanes: true })
            return new(fullText, recognized, count, invalid, inference.NormalText, inference.BuildPanes(), pending);
        return new(fullText, recognized, count, invalid, normal?.ToString() ?? fullText, tmux.BuildPanes(), pending);
    }

    // Retry only a failed, unterminated final line as a streaming JSON prefix.
    // An already invalid token still throws even if more bytes might arrive.
    private static bool IsIncomplete(string line)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(line), isFinalBlock: false, state: default);
        try
        {
            while (reader.Read()) { }
            return true;
        }
        catch (JsonException) { return false; }
    }

    internal static string? StringField(this JsonElement item, string name) =>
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

    public SaruTermTranscript Fork()
    {
        var copy = new SaruTermTranscript
        {
            state = state, cursor = cursor, parameter = parameter,
            hasMoreParameters = hasMoreParameters, clearing = clearing
        };
        copy.history.Append(history);
        copy.line.Append(line);
        return copy;
    }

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
        Seal();
    }

    // A new observation cannot overwrite text or finish an escape sequence from
    // a previous interval. Preserve the text without inventing a line break.
    public void Seal()
    {
        history.Append(line);
        line.Clear();
        cursor = 0;
        state = State.Text;
        clearing = false;
    }

    // Keep the provisional transcript of an alternate screen unless it proves
    // to be a split tmux display. The complete terminal transcript is independent.
    public int Mark()
    {
        Seal();
        return history.Length;
    }

    public void DiscardAfter(int mark)
    {
        Seal();
        history.Length = mark;
    }

    public override string ToString() => history.ToString() + line;
}
