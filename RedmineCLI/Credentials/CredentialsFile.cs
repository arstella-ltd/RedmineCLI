using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

using VYaml.Annotations;
using VYaml.Serialization;

namespace RedmineCLI.Credentials;

/// <summary>
/// --insecure-storage を指定したプロファイルの API キーを平文で保存する credentials.yml
/// </summary>
public sealed class CredentialsFile : IApiKeyStore
{
    private readonly string _path;

    public CredentialsFile(string path)
    {
        _path = path;
    }

    public string? Get(ApiKeyId id)
    {
        var entry = Load().Profiles.GetValueOrDefault(id.Account);
        return string.IsNullOrEmpty(entry?.ApiKey) ? null : entry.ApiKey;
    }

    public void Set(ApiKeyId id, string apiKey)
    {
        var content = Load();
        content.Profiles[id.Account] = new CredentialsFileEntry { ApiKey = apiKey };
        Save(content);
    }

    public bool Delete(ApiKeyId id)
    {
        var content = Load();
        if (!content.Profiles.Remove(id.Account))
            return false;

        if (content.Profiles.Count == 0)
            File.Delete(_path);
        else
            Save(content);

        return true;
    }

    private CredentialsFileContent Load()
    {
        if (!File.Exists(_path))
            return new CredentialsFileContent();

        try
        {
            var content = YamlSerializer.Deserialize<CredentialsFileContent?>(File.ReadAllBytes(_path)) ?? new CredentialsFileContent();
            content.Profiles ??= [];
            return content;
        }
        catch (Exception ex)
        {
            // 解析エラーの詳細はファイルの内容を含みうるため、メッセージへ転記しない
            throw new ApiKeyStoreException($"Failed to read credentials file '{_path}'.", ex is YamlSerializerException ? null : ex);
        }
    }

    private void Save(CredentialsFileContent content)
    {
        // 権限を絞った一時ファイルへ書いてから置き換え、他のユーザーが読める瞬間を作らない
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (var stream = CreatePrivateFile(temporaryPath))
            {
                stream.Write(Encoding.UTF8.GetBytes(YamlSerializer.SerializeToString(content)));
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporaryPath);
            throw new ApiKeyStoreException($"Failed to write credentials file '{_path}': {ex.Message}", ex);
        }
    }

    private static FileStream CreatePrivateFile(string path)
    {
        if (OperatingSystem.IsWindows())
            return CreateWithUserOnlyAcl(path);

        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateWithUserOnlyAcl(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));

        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
    }
}

[YamlObject(NamingConvention.SnakeCase)]
public partial class CredentialsFileContent
{
    /// <summary>キーは <see cref="ApiKeyId.Account"/> (URL とプロファイル名)</summary>
    public Dictionary<string, CredentialsFileEntry> Profiles { get; set; } = [];
}

[YamlObject(NamingConvention.SnakeCase)]
public partial class CredentialsFileEntry
{
    public string ApiKey { get; set; } = string.Empty;
}
