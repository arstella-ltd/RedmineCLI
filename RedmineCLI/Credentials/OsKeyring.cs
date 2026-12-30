namespace RedmineCLI.Credentials;

/// <summary>
/// 実行中の OS に対応するキーリングを選ぶ
/// </summary>
public static class OsKeyring
{
    public const string ServiceName = "redmine-cli";

    public static IApiKeyStore Create()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsKeyring();
        if (OperatingSystem.IsMacOS())
            return new MacOsKeyring();
        if (OperatingSystem.IsLinux())
            return new LinuxKeyring();

        return new UnsupportedKeyring();
    }

    private sealed class UnsupportedKeyring : IApiKeyStore
    {
        public string? Get(ApiKeyId id) => throw Unsupported();
        public void Set(ApiKeyId id, string apiKey) => throw Unsupported();
        public bool Delete(ApiKeyId id) => throw Unsupported();

        private static ApiKeyStoreException Unsupported() => new("No OS keyring is supported on this platform.");
    }
}
