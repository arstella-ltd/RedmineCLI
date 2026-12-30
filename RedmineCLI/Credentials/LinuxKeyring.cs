namespace RedmineCLI.Credentials;

/// <summary>
/// Linux の Secret Service (GNOME Keyring、KWallet など) を secret-tool で操作する
/// </summary>
public sealed class LinuxKeyring : IApiKeyStore
{
    private const string MissingHint = "Install libsecret-tools (Debian/Ubuntu) or libsecret (Fedora/Arch).";

    private readonly string _command;

    public LinuxKeyring(string command = "secret-tool")
    {
        _command = command;
    }

    public string? Get(ApiKeyId id)
    {
        var result = Run(null, "lookup", id);
        if (result.ExitCode == 0)
            return result.Output.TrimEnd('\r', '\n');

        // 未登録の場合は、エラー出力なしで終了コード 1 になる
        return result.Error.Length == 0 ? null : throw Failure("read from", result);
    }

    public void Set(ApiKeyId id, string apiKey)
    {
        var result = Run(apiKey, "store", id, $"--label=RedmineCLI ({id.Account})");
        if (result.ExitCode != 0)
            throw Failure("write to", result);
    }

    public bool Delete(ApiKeyId id)
    {
        if (Get(id) == null)
            return false;

        var result = Run(null, "clear", id);
        return result.ExitCode == 0 ? true : throw Failure("delete from", result);
    }

    private KeyringCommand.Result Run(string? input, string operation, ApiKeyId id, params string[] options) =>
        KeyringCommand.Run(_command, MissingHint, input,
            [operation, .. options, "service", OsKeyring.ServiceName, "username", id.Account]);

    private static ApiKeyStoreException Failure(string operation, KeyringCommand.Result result) =>
        new($"Failed to {operation} the Secret Service keyring (exit code {result.ExitCode}): {result.Error}");
}
