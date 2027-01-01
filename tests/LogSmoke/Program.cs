using System.IO;
using System.Text.Json;
using SaruJL;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}
static string Output(string text) => JsonSerializer.Serialize(new { @event = "output", data = new { text } });
static void Verify(string expected, params string[] chunks)
{
    var doc = LogReader.Parse("\ufeff" + string.Join("\r\n", chunks.Select(Output)));
    Check(doc.IsSaruTerm && doc.InvalidCount == 0 && doc.Count == chunks.Length, "Metadata");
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
Check(mixed.Count == 7 && mixed.InvalidCount == 3 && mixed.Text == "OK!", "Malformed/partial input or duplicate echo");
Check(!LogReader.Parse("42\n{}\n").IsSaruTerm && LogReader.Parse("").Count == 0, "Generic/empty JSONL");
if (args is [string file])
{
    var sample = LogReader.Parse(File.ReadAllText(file));
    Check(sample is { Count: 38, InvalidCount: 0, IsSaruTerm: true }, "Unexpected sample metadata");
    var rows = sample.Text.ReplaceLineEndings("\n").TrimEnd().Split('\n');
    Check(rows.Length == 7 && rows[1] == "$ ls" && rows[2].Contains("miniconda3") && rows[4] == "$ exit" &&
          rows[5] == "logout" && rows[6].Contains("コード 0") && !sample.Text.Contains('\x1b'), "Unexpected sample output");
    Console.WriteLine("Sample OK: 38 records, 7 transcript lines.");
}
Console.WriteLine("Log OK: control sequences, fragments, edits, Japanese, malformed and partial records.");
