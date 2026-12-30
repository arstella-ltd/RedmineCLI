namespace RedmineCLI.Services;

/// <summary>
/// 設定ファイルの置き場所。REDMINE_CONFIG_DIR で変更できる。
/// </summary>
public static class ConfigPaths
{
    public const string EnvironmentVariable = "REDMINE_CONFIG_DIR";

    public static string Directory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overridden))
                return Path.GetFullPath(overridden);

            return OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "redmine")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "redmine");
        }
    }

    public static string ConfigFile => Path.Combine(Directory, "config.yml");

    public static string CredentialsFile => Path.Combine(Directory, "credentials.yml");
}
