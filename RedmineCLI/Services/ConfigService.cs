using System.IO.Abstractions;
using System.Text;
using System.Text.RegularExpressions;

using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Models;

using VYaml.Serialization;

namespace RedmineCLI.Services;

public partial class ConfigService : IConfigService
{
    private readonly IFileSystem _fileSystem;
    private readonly string _configPath;

    public ConfigService() : this(new FileSystem())
    {
    }

    public ConfigService(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
        _configPath = ConfigPaths.ConfigFile;
    }

    public async Task<Config> LoadConfigAsync()
    {
        if (!_fileSystem.File.Exists(_configPath))
        {
            return new Config
            {
                CurrentProfile = "default",
                Profiles = new Dictionary<string, Profile>
                {
                    ["default"] = new Profile { Name = "default" }
                },
                Preferences = new Preferences()
            };
        }

        try
        {
            var yaml = Encoding.UTF8.GetBytes(UpgradeLegacyKeys(await _fileSystem.File.ReadAllTextAsync(_configPath)));
            var config = YamlSerializer.Deserialize<ConfigFile>(yaml)
                .ToConfig(YamlSerializer.Deserialize<LegacyConfigFile>(yaml).Preferences);

            foreach (var (name, profile) in config.Profiles)
            {
                profile.Name = name;
            }

            return config;
        }
        catch (Exception ex)
        {
            throw new ValidationException($"Failed to load configuration file: {ex.Message}", ex);
        }
    }

    public async Task SaveConfigAsync(Config config)
    {
        try
        {
            var directory = _fileSystem.Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(directory) && !_fileSystem.Directory.Exists(directory))
            {
                _fileSystem.Directory.CreateDirectory(directory);
            }

            var yaml = YamlSerializer.SerializeToString(ConfigFile.From(config));
            await _fileSystem.File.WriteAllTextAsync(_configPath, yaml);
        }
        catch (Exception ex)
        {
            throw new ValidationException($"Failed to save configuration file: {ex.Message}", ex);
        }
    }

    public async Task<Profile?> GetActiveProfileAsync()
    {
        var saved = GetSavedProfile(await LoadConfigAsync());

        var url = Environment.GetEnvironmentVariable(CredentialService.UrlEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(url) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CredentialService.EnvironmentVariable)))
        {
            return saved;
        }

        if (!RedmineUrl.TryNormalize(url, out var environmentUrl, out var error))
        {
            throw new ValidationException($"{CredentialService.UrlEnvironmentVariable} is invalid: {error}");
        }

        // 環境変数のキーは環境変数の URL にだけ送る。別サーバーのユーザー名や既定のプロジェクトは引き継がない。
        return saved != null && RedmineUrl.TryNormalize(saved.Url, out var savedUrl, out _) && savedUrl == environmentUrl
            ? saved
            : new Profile
            {
                Name = "(environment)",
                Url = environmentUrl,
                TimeFormat = saved?.TimeFormat ?? TimeFormat.Relative,
                OutputFormat = saved?.OutputFormat ?? "table"
            };
    }

    private static Profile? GetSavedProfile(Config config) => config.Profiles.GetValueOrDefault(config.CurrentProfile);

    public async Task SwitchProfileAsync(string profileName)
    {
        var config = await LoadConfigAsync();

        if (!config.Profiles.ContainsKey(profileName))
        {
            throw new ValidationException($"Profile '{profileName}' not found");
        }

        config.CurrentProfile = profileName ?? string.Empty;
        await SaveConfigAsync(config);
    }

    public async Task CreateProfileAsync(Profile profile)
    {
        if (string.IsNullOrEmpty(profile.Name))
        {
            throw new ValidationException("Profile name is required");
        }

        var config = await LoadConfigAsync();

        if (config.Profiles.ContainsKey(profile.Name))
        {
            throw new ValidationException($"Profile '{profile.Name}' already exists");
        }

        config.Profiles[profile.Name] = profile;

        // Set as active if it's the first profile
        if (string.IsNullOrEmpty(config.CurrentProfile))
        {
            config.CurrentProfile = profile.Name;
        }

        await SaveConfigAsync(config);
    }

    public async Task DeleteProfileAsync(string profileName)
    {
        var config = await LoadConfigAsync();

        if (!config.Profiles.ContainsKey(profileName))
        {
            throw new ValidationException($"Profile '{profileName}' not found");
        }

        config.Profiles.Remove(profileName);

        // Clear active profile if deleted
        if (config.CurrentProfile == profileName)
        {
            config.CurrentProfile = config.Profiles.Keys.FirstOrDefault() ?? string.Empty;
        }

        await SaveConfigAsync(config);
    }

    public async Task UpdatePreferencesAsync(string key, string value)
    {
        var config = await LoadConfigAsync();
        var activeProfile = GetSavedProfile(config);

        if (activeProfile == null)
        {
            throw new ValidationException("No active profile is configured");
        }

        activeProfile.Preferences ??= new Preferences();

        switch (key.ToLower())
        {
            case "editor":
                activeProfile.Preferences.Editor = value;
                break;
            case "dateformat":
                activeProfile.Preferences.DateFormat = value;
                break;
            case "timeformat":
                activeProfile.Preferences.TimeFormat = value;
                break;
            case "pagesize":
                if (!int.TryParse(value, out var pageSize) || pageSize <= 0)
                {
                    throw new ValidationException("PageSize must be a positive integer");
                }
                activeProfile.Preferences.PageSize = pageSize;
                break;
            default:
                throw new ValidationException($"Unknown preference key: {key}");
        }

        await SaveConfigAsync(config);
    }

    /// <summary>
    /// 0.9 系までの config.yml (camelCase) のキーを現在の snake_case に置き換える。
    /// 旧形式の apiKey は読み込まず、次の保存時に取り除かれる。
    /// </summary>
    private static string UpgradeLegacyKeys(string yaml) =>
        LegacyMarkerRegex().IsMatch(yaml)
            ? LegacyKeyRegex().Replace(yaml, match => LegacyKeys[match.Value])
            : yaml;

    private static readonly Dictionary<string, string> LegacyKeys = new()
    {
        ["currentProfile"] = "current_profile",
        ["defaultProject"] = "default_project",
        ["userName"] = "user_name",
        ["TimeFormat"] = "time_format",
        ["outputFormat"] = "output_format",
        ["defaultFormat"] = "default_format",
        ["pageSize"] = "page_size",
        ["useColors"] = "use_colors",
        ["dateFormat"] = "date_format",
        ["timeFormat"] = "time_format"
    };

    [GeneratedRegex(@"^currentProfile:", RegexOptions.Multiline)]
    private static partial Regex LegacyMarkerRegex();

    [GeneratedRegex(@"(?<=^ *)(currentProfile|defaultProject|userName|TimeFormat|outputFormat|defaultFormat|pageSize|useColors|dateFormat|timeFormat)(?=:)", RegexOptions.Multiline)]
    private static partial Regex LegacyKeyRegex();
}
