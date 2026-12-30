using RedmineCLI.Models;

namespace RedmineCLI.Services;

public interface IConfigService
{
    Task<Config> LoadConfigAsync();
    Task SaveConfigAsync(Config config);

    /// <summary>REDMINE_URL と REDMINE_API_KEY の両方があればその接続先、なければ現在のプロファイルを返す</summary>
    Task<Profile?> GetActiveProfileAsync();

    Task SwitchProfileAsync(string profileName);
    Task CreateProfileAsync(Profile profile);
    Task DeleteProfileAsync(string profileName);
    Task UpdatePreferencesAsync(string key, string value);
}
