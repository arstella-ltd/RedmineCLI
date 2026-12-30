using VYaml.Annotations;

namespace RedmineCLI.Models;

/// <summary>
/// config.yml の形式。Go、Rust、Blood 版と同じキーを使い、同じファイルを共有できるようにする。
/// </summary>
[YamlObject(NamingConvention.SnakeCase)]
public partial class ConfigFile
{
    public string? CurrentProfile { get; set; }

    // default_project は、他の版と同じくプロファイルごとに持つ
    public Dictionary<string, Profile>? Profiles { get; set; }
    public string? TimeFormat { get; set; }
    public string? OutputFormat { get; set; }
    public int? PageSize { get; set; }

    // 以下は C# 版だけのキー
    public string? Timezone { get; set; }
    public string? Editor { get; set; }

    public static ConfigFile From(Config config) => new()
    {
        CurrentProfile = config.CurrentProfile,
        Profiles = config.Profiles,
        TimeFormat = config.Preferences.Time.Format,
        OutputFormat = config.Preferences.DefaultFormat,
        PageSize = config.Preferences.PageSize,
        Timezone = config.Preferences.Time.Timezone,
        Editor = config.Preferences.Editor
    };

    /// <param name="legacy">以前の版が書いた preferences。最上位にないキーの値に使う。</param>
    public Config ToConfig(Preferences? legacy)
    {
        var preferences = legacy ?? new Preferences();
        preferences.Time.Format = TimeFormat ?? preferences.Time.Format;
        preferences.Time.Timezone = Timezone ?? preferences.Time.Timezone;
        preferences.DefaultFormat = OutputFormat ?? preferences.DefaultFormat;
        preferences.PageSize = PageSize ?? preferences.PageSize;
        preferences.Editor = Editor ?? preferences.Editor;

        return new Config
        {
            CurrentProfile = CurrentProfile ?? "default",
            Profiles = Profiles ?? new(),
            Preferences = preferences
        };
    }
}

/// <summary>
/// 以前の版が config.yml に書いた preferences。書き戻すと Rust 版が最上位の値より優先するため、読み取りだけに使う。
/// </summary>
[YamlObject(NamingConvention.SnakeCase)]
public partial class LegacyConfigFile
{
    public Preferences? Preferences { get; set; }
}
