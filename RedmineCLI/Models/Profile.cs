using RedmineCLI.Exceptions;

using VYaml.Annotations;

namespace RedmineCLI.Models;

[YamlObject(NamingConvention.SnakeCase)]
public partial class Profile
{
    // config.yml では profiles のキーが名前を表すため、読み込み時にキーから設定する
    [YamlIgnore]
    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    // 列挙型は文字列としてシリアライズする（AOT 互換性のため）
    [YamlMember("auth_storage")]
    public string AuthStorageString
    {
        get => AuthStorage == AuthStorage.File ? "file" : "keyring";
        set => AuthStorage = value switch
        {
            null or "" or "keyring" => AuthStorage.Keyring,
            "file" => AuthStorage.File,
            _ => throw new ValidationException($"Unknown auth_storage '{value}'. Valid values are: keyring, file")
        };
    }

    [YamlIgnore]
    public AuthStorage AuthStorage { get; set; } = AuthStorage.Keyring;

    public string? DefaultProject { get; set; }
    public string? UserName { get; set; }

    [YamlMember("time_format")]
    public string TimeFormatString
    {
        get => TimeFormat.ToString().ToLowerInvariant();
        set => TimeFormat = value?.ToLowerInvariant() switch
        {
            "absolute" => TimeFormat.Absolute,
            "utc" => TimeFormat.Utc,
            _ => TimeFormat.Relative
        };
    }

    [YamlIgnore]
    public TimeFormat TimeFormat { get; set; } = TimeFormat.Relative;

    // 省略されたキーには null が渡る
    public string OutputFormat { get; set => field = value ?? "table"; } = "table";
    public Preferences? Preferences { get; set; }
}
