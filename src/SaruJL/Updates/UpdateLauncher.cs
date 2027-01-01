using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SaruJL.Updates;

internal static class UpdateLauncher
{
    internal static void Start(PreparedUpdate update, string? document, bool raw)
    {
        var info = StartInfo(update, AppContext.BaseDirectory, Environment.ProcessId, document, raw);
        using var process = Process.Start(info) ?? throw new IOException("更新用プロセスを起動できませんでした。");
    }

    internal static ProcessStartInfo StartInfo(PreparedUpdate update, string installation, int processId,
        string? document, bool raw, bool showErrors = true)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installation));
        if (!Path.IsPathFullyQualified(installation) || Path.GetDirectoryName(target) is not string parent ||
            !File.Exists(Path.Combine(target, "SaruJL.exe")))
            throw new ArgumentException("SaruJLの更新先を確認できません。");
        // A file path is passed as a single argument to the viewer, never to the shell.
        string arguments = File.Exists(document) ? $"\"{Path.GetFullPath(document)}\"" : "";
        string transaction = Path.Combine(parent, ".SaruJL-update-" + Guid.NewGuid().ToString("N"));
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Target = target, Stage = update.StageDirectory, Transaction = transaction,
            ProcessId = processId, Arguments = arguments, ShowErrors = showErrors, update.Manifest
        });
        string path = Path.Combine(update.JobDirectory, "request.json");
        File.WriteAllBytes(path, request);

        // Only the script embedded in the currently running application is executed.
        using var resource = typeof(UpdateLauncher).Assembly.GetManifestResourceStream("SaruJL.Updates.ApplyUpdate.ps1")
            ?? throw new InvalidOperationException("更新用のスクリプトが見つかりません。");
        using var reader = new StreamReader(resource);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory
        };
        start.Environment["SARUJL_UPDATE_REQUEST"] = path;
        start.Environment["SARUJL_UPDATE_DIGEST"] = Convert.ToHexString(SHA256.HashData(request));
        start.Environment["SARUJL_RESTORE_RAW"] = raw ? "1" : "0";
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(reader.ReadToEnd())));
        Directory.CreateDirectory(transaction);
        return start;
    }
}
