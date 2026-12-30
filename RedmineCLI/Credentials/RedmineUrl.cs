namespace RedmineCLI.Credentials;

/// <summary>
/// Redmine の接続先 URL を扱う。サブパス (例: https://host/redmine) を保持する。
/// </summary>
public static class RedmineUrl
{
    /// <summary>
    /// 表記の揺れをなくした接続先 URL を返す。スキームとホストは小文字にし、既定のポートと末尾の / を除く。
    /// </summary>
    public static bool TryNormalize(string? url, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "URL cannot be empty";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Invalid URL format. Please provide a valid HTTP/HTTPS URL.";
            return false;
        }

        // config.yml に秘密情報を書かないため、URL に埋め込まれた認証情報は受け付けない
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "URL must not contain a username or password.";
            return false;
        }

        normalized = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
        return true;
    }

    /// <summary>
    /// 相対パスを結合してもサブパスが失われない、末尾が / の基底アドレスを返す。
    /// </summary>
    public static Uri ToBaseAddress(string url) => new(url.TrimEnd('/') + "/");
}
