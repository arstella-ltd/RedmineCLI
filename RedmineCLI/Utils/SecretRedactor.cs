using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace RedmineCLI.Utils;

/// <summary>
/// 送信した API キーを、エラーとログの文字列から取り除く。サーバーは受け取ったキーを応答や転送先 URL に含めて返しうる。
/// </summary>
public static class SecretRedactor
{
    public const string Placeholder = "[REDACTED]";

    private static readonly Lock _lock = new();
    private static volatile string[] _secrets = [];

    public static void Register(string secret)
    {
        // URL と JSON の中では、記号がエスケープされた表記になる
        string[] forms = [secret, Uri.EscapeDataString(secret), JsonEncodedText.Encode(secret).ToString()];

        lock (_lock)
        {
            _secrets = _secrets.Union(forms).OrderByDescending(form => form.Length).ToArray();
        }
    }

    [return: NotNullIfNotNull(nameof(text))]
    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        // URL のホスト名は小文字に変換されるため、大文字と小文字を区別しない
        foreach (var secret in _secrets)
            text = text.Replace(secret, Placeholder, StringComparison.OrdinalIgnoreCase);

        return text;
    }
}
