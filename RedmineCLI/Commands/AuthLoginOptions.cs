namespace RedmineCLI.Commands;

/// <summary>
/// auth login のオプション
/// </summary>
public class AuthLoginOptions
{
    public string? Url { get; set; }
    public string? ProfileName { get; set; }

    /// <summary>API キーを標準入力から読む</summary>
    public bool WithToken { get; set; }

    /// <summary>API キーを credentials.yml に平文で保存する</summary>
    public bool InsecureStorage { get; set; }

    public string? ApiKey { get; set; }
}
