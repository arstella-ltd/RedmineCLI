namespace RedmineCLI.Credentials;

/// <summary>
/// 保存した API キーを指す。確認済みの接続先以外へ送らないよう、どの保存先でも URL を含む <see cref="Account"/> で引く。
/// </summary>
public sealed record ApiKeyId(string BaseUrl, string Profile)
{
    public string Account => $"{BaseUrl}|{Profile}";
}

/// <summary>
/// API キーの保存先
/// </summary>
public interface IApiKeyStore
{
    /// <summary>保存されていなければ null を返す。保存先を利用できない場合は例外を投げる。</summary>
    string? Get(ApiKeyId id);

    void Set(ApiKeyId id, string apiKey);

    /// <summary>削除した場合は true、保存されていなかった場合は false を返す。</summary>
    bool Delete(ApiKeyId id);
}

/// <summary>
/// API キーの保存先を利用できないことを表す。メッセージに API キーを含めない。
/// </summary>
public class ApiKeyStoreException : Exception
{
    public ApiKeyStoreException(string message, Exception? innerException = null) : base(message, innerException)
    {
    }
}
