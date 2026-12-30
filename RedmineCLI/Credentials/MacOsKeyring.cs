namespace RedmineCLI.Credentials;

/// <summary>
/// macOS のログインキーチェーンを security で操作する
/// </summary>
public sealed class MacOsKeyring : IApiKeyStore
{
    private const int ItemNotFound = 44;
    private const string MissingHint = "The macOS security tool is required to use the login keychain.";

    private readonly string _command;

    public MacOsKeyring(string command = "/usr/bin/security")
    {
        _command = command;
    }

    public string? Get(ApiKeyId id)
    {
        var result = Run(null, "find-generic-password", "-s", OsKeyring.ServiceName, "-a", id.Account, "-w");
        return result.ExitCode switch
        {
            0 => result.Output.TrimEnd('\r', '\n'),
            ItemNotFound => null,
            _ => throw Failure("read from", result)
        };
    }

    public void Set(ApiKeyId id, string apiKey)
    {
        // -w に値を付けると引数として見えるため、対話モード (-i) の標準入力でコマンドごと渡す
        var command = $"add-generic-password -U -s {Quote(OsKeyring.ServiceName)} -a {Quote(id.Account)} -w {Quote(apiKey)}\n";
        var result = Run(command, "-i");

        // 対話モードの終了コードは個々のコマンドの失敗を表すとは限らないため、読み戻して確かめる
        if (result.ExitCode != 0 || Get(id) != apiKey)
            throw new ApiKeyStoreException($"Failed to write to the macOS keychain (exit code {result.ExitCode}).");
    }

    public bool Delete(ApiKeyId id)
    {
        var result = Run(null, "delete-generic-password", "-s", OsKeyring.ServiceName, "-a", id.Account);
        return result.ExitCode switch
        {
            0 => true,
            ItemNotFound => false,
            _ => throw Failure("delete from", result)
        };
    }

    private KeyringCommand.Result Run(string? input, params string[] arguments) =>
        KeyringCommand.Run(_command, MissingHint, input, arguments);

    private static string Quote(string value) =>
        value.AsSpan().ContainsAny('\r', '\n')
            ? throw new ApiKeyStoreException("Profile names and API keys must not contain line breaks.")
            : $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    private static ApiKeyStoreException Failure(string operation, KeyringCommand.Result result) =>
        new($"Failed to {operation} the macOS keychain (exit code {result.ExitCode}): {result.Error}");
}
