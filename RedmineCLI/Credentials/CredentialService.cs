using RedmineCLI.Exceptions;
using RedmineCLI.Models;
using RedmineCLI.Services;

namespace RedmineCLI.Credentials;

public enum ApiKeySource
{
    Env,
    Keyring,
    File
}

/// <summary>
/// 解決済みの API キー。ログに出しても値が漏れないよう、ToString は値を含めない。
/// </summary>
public sealed class ResolvedApiKey(string value, ApiKeySource source)
{
    public string Value { get; } = value;
    public ApiKeySource Source { get; } = source;

    public override string ToString() => $"[API key from {Source}]";
}

public interface ICredentialService
{
    /// <summary>REDMINE_API_KEY、プロファイルが指定する保存先の順に探す。見つからなければ null を返す。</summary>
    ResolvedApiKey? Resolve(Profile profile);

    /// <summary>プロファイルが指定する保存先へ保存する。失敗しても別の保存先へは切り替えない。</summary>
    void Store(Profile profile, string apiKey);

    /// <summary>プロファイルが指定する保存先から削除する。</summary>
    bool Delete(Profile profile);
}

public class CredentialService : ICredentialService
{
    public const string EnvironmentVariable = "REDMINE_API_KEY";

    /// <summary>REDMINE_API_KEY の接続先。REDMINE_API_KEY と一緒に指定した場合だけ使う。</summary>
    public const string UrlEnvironmentVariable = "REDMINE_URL";

    private readonly IApiKeyStore _keyring;
    private readonly IApiKeyStore _file;

    public CredentialService() : this(OsKeyring.Create(), new CredentialsFile(ConfigPaths.CredentialsFile))
    {
    }

    public CredentialService(IApiKeyStore keyring, IApiKeyStore file)
    {
        _keyring = keyring;
        _file = file;
    }

    public ResolvedApiKey? Resolve(Profile profile)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable)?.Trim();
        if (!string.IsNullOrEmpty(fromEnvironment))
            return new ResolvedApiKey(EnsureValid(fromEnvironment), ApiKeySource.Env);

        // 接続先が未設定のプロファイルに保存済みのキーはない
        if (string.IsNullOrEmpty(profile.Url))
            return null;

        var stored = StoreFor(profile).Get(IdOf(profile));
        if (string.IsNullOrEmpty(stored))
            return null;

        var source = profile.AuthStorage == AuthStorage.File ? ApiKeySource.File : ApiKeySource.Keyring;
        return new ResolvedApiKey(EnsureValid(stored), source);
    }

    public void Store(Profile profile, string apiKey) => StoreFor(profile).Set(IdOf(profile), EnsureValid(apiKey));

    public bool Delete(Profile profile) => !string.IsNullOrEmpty(profile.Url) && StoreFor(profile).Delete(IdOf(profile));

    /// <summary>
    /// HTTP ヘッダーに載せられない値を拒否する。HttpClient の例外は値をメッセージに含めるため、先に調べる。
    /// </summary>
    public static string EnsureValid(string apiKey) =>
        apiKey.Length > 0 && !apiKey.AsSpan().ContainsAnyExceptInRange('!', '~')
            ? apiKey
            : throw new ValidationException("API key is empty or contains invalid characters.");

    private IApiKeyStore StoreFor(Profile profile) => profile.AuthStorage == AuthStorage.File ? _file : _keyring;

    private static ApiKeyId IdOf(Profile profile) =>
        RedmineUrl.TryNormalize(profile.Url, out var baseUrl, out var error)
            ? new ApiKeyId(baseUrl, profile.Name)
            : throw new ValidationException($"Profile '{profile.Name}' has an invalid URL: {error}");
}
