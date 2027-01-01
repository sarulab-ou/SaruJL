using System.IO;
using System.Text;

namespace SaruJL;

internal static class LogFile
{
    private const int MaxBytes = 64 * 1024 * 1024;

    internal static string ReadSnapshot(string path)
    {
        // SaruTerm may still be recording. Read exactly the size seen when we opened it.
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        if (length > MaxBytes) throw new IOException("64 MiB 以下のファイルを選択してください。");
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        var content = bytes.AsSpan();
        if (content.StartsWith(Encoding.UTF8.Preamble)) content = content[Encoding.UTF8.Preamble.Length..];
        return Encoding.UTF8.GetString(content);
    }
}
