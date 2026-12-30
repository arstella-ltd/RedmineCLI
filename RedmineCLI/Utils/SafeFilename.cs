namespace RedmineCLI.Utils;

/// <summary>
/// サーバーが返したファイル名を、保存先フォルダーの外を指さず、Windows の予約名にもならない名前にする。
/// どの OS でも同じ名前で保存されるよう、実行中の OS によらず同じ規則を使う。
/// </summary>
public static class SafeFilename
{
    private const string Fallback = "attachment";

    private static readonly HashSet<string> _deviceNames = new(
        new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }
            // Windows は上付き数字も番号として扱う
            .Concat("0123456789¹²³".SelectMany(digit => new[] { $"COM{digit}", $"LPT{digit}" })),
        StringComparer.OrdinalIgnoreCase);

    public static string From(string? filename)
    {
        var baseName = (filename ?? string.Empty).Split('/', '\\')[^1];
        var allowed = string.Concat(baseName.Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c)));

        // Windows は末尾の点と空白を無視する。"." と ".." もここで空になる。
        var name = allowed.TrimEnd('.', ' ').TrimStart();
        if (name.Length == 0)
            return Fallback;

        // 予約名は拡張子が付いていてもデバイスを指す
        return _deviceNames.Contains(name.Split('.')[0].TrimEnd()) ? $"_{name}" : name;
    }
}
