using System.Text.RegularExpressions;

namespace SaruJL;

// A null pane is the normal terminal. Display names can change or coincide;
// selection and reading positions always use the unmodified server/pane IDs.
internal sealed class PaneTab(TmuxPane? pane)
{
    public TmuxPane? Pane => pane;
    public string Label => pane == null ? "通常端末" :
        pane.IsEstimated ? $"{Value(pane.Title, "ペイン")}（推定）" :
        Value(pane.Title, Value(pane.Command, "ペイン"));
    public string Id => pane == null || pane.IsEstimated ? "" : SingleLine(pane.PaneId);
    public string Name => pane == null || pane.IsEstimated ? Label : $"{Label}  {Id}";

    public string Location => pane == null || pane.IsEstimated ? "" :
        $"{NamedId(pane.SessionName, pane.SessionId)}  /  {NamedId(pane.WindowName, pane.WindowId)}";

    public string Details => pane == null ? "ペインに分けて表示する区間を除いた通常の端末" :
        pane.IsEstimated ? "端末の画面からペインの位置と出力を推定しました。\n一部の出力が抜けたり、別のペインの内容が混じったりすることがあります。" :
        $"{Name}\nセッション / ウィンドウ　{Location}\nサーバー　{SingleLine(pane.ServerId)}" +
        (string.IsNullOrWhiteSpace(pane.Command) ? "" : $"\nコマンド　{SingleLine(pane.Command)}") +
        (pane.IsClosed ? "\n記録対象から外れたペイン" : "");

    private static string NamedId(string name, string id) =>
        string.IsNullOrWhiteSpace(name) ? Value(id, "不明") : $"{SingleLine(name)} ({SingleLine(id)})";

    private static string Value(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : SingleLine(value);

    // Keep log-supplied metadata on one line in the UI. The original is in JSON Lines.
    private static string SingleLine(string value)
    {
        if (value.Length > 160) value = value[..(char.IsHighSurrogate(value[159]) ? 159 : 160)] + "…";
        return Regex.Replace(value, @"[\p{Cc}\p{Zl}\p{Zp}\u202A-\u202E\u2066-\u2069]", " ");
    }
}
