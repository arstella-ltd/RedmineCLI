using RedmineCLI.Credentials;

namespace RedmineCLI.Tests.TestInfrastructure;

public sealed class InMemoryApiKeyStore : IApiKeyStore
{
    public Dictionary<string, string> Keys { get; } = [];

    /// <summary>設定すると、すべての操作がこの例外で失敗する</summary>
    public ApiKeyStoreException? Failure { get; set; }

    public string? Get(ApiKeyId id) => Available().GetValueOrDefault(id.Account);

    public void Set(ApiKeyId id, string apiKey) => Available()[id.Account] = apiKey;

    public bool Delete(ApiKeyId id) => Available().Remove(id.Account);

    private Dictionary<string, string> Available() => Failure == null ? Keys : throw Failure;
}
