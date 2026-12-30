using System.Globalization;

using RedmineCLI.Exceptions;
using RedmineCLI.Models;

namespace RedmineCLI.Commands;

/// <summary>
/// config コマンドで読み書きできる設定
/// </summary>
/// <param name="Name">正式なキー名</param>
/// <param name="Aliases">0.9 系から使われている別名</param>
/// <param name="Get">現在の値。未設定の場合は null を返す。</param>
/// <param name="Set">値を検証して設定する。不正な場合は <see cref="ValidationException"/> を投げる。</param>
internal sealed record ConfigKey(string Name, string[] Aliases, Func<Config, string?> Get, Action<Config, string> Set)
{
    public static readonly ConfigKey[] All =
    [
        new("current_profile", [],
            config => config.CurrentProfile,
            (config, value) => config.CurrentProfile = config.Profiles.ContainsKey(value)
                ? value
                : throw new ValidationException($"Profile '{value}' not found")),
        new("default_project", [],
            config => CurrentProfile(config)?.DefaultProject,
            (config, value) => (CurrentProfile(config) ?? throw new ValidationException($"Profile '{config.CurrentProfile}' not found"))
                .DefaultProject = value.Length == 0 ? null : value),
        new("time_format", ["time.format"],
            config => config.Preferences.Time.Format,
            (config, value) => config.Preferences.Time.Format = OneOf("time format", value, "relative", "absolute", "utc")),
        new("time.timezone", [],
            config => config.Preferences.Time.Timezone,
            (config, value) => config.Preferences.Time.Timezone = value),
        new("output_format", ["defaultformat"],
            config => config.Preferences.DefaultFormat,
            (config, value) => config.Preferences.DefaultFormat = OneOf("output format", value, "table", "json")),
        new("page_size", ["pagesize"],
            config => config.Preferences.PageSize.ToString(CultureInfo.InvariantCulture),
            (config, value) => config.Preferences.PageSize = int.TryParse(value, out var size) && size is >= 1 and <= 100
                ? size
                : throw new ValidationException("Page size must be a number between 1 and 100")),
        new("editor", [],
            config => config.Preferences.Editor,
            (config, value) => config.Preferences.Editor = value)
    ];

    public static ConfigKey? Find(string name) =>
        All.FirstOrDefault(key => key.Aliases.Prepend(key.Name).Contains(name, StringComparer.OrdinalIgnoreCase));

    private static Profile? CurrentProfile(Config config) => config.Profiles.GetValueOrDefault(config.CurrentProfile);

    private static string OneOf(string label, string value, params string[] choices) =>
        choices.FirstOrDefault(choice => choice.Equals(value, StringComparison.OrdinalIgnoreCase))
        ?? throw new ValidationException($"Invalid {label}. Valid values are: {string.Join(", ", choices)}");
}
