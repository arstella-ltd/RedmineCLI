using System.Diagnostics;

using Microsoft.Extensions.Logging;

using RedmineCLI.Credentials;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Utils;

namespace RedmineCLI.Extensions;

/// <summary>
/// Executes RedmineCLI extensions as separate processes
/// </summary>
public class ExtensionExecutor : IExtensionExecutor
{
    private static readonly string[] _executableSuffixes = OperatingSystem.IsWindows()
        ? [".exe", ".cmd", ".bat"]
        : ["", ".sh"];

    private readonly IConfigService _configService;
    private readonly ICredentialService _credentialService;
    private readonly ILogger<ExtensionExecutor> _logger;

    public ExtensionExecutor(IConfigService configService, ICredentialService credentialService, ILogger<ExtensionExecutor> logger)
    {
        _configService = configService;
        _credentialService = credentialService;
        _logger = logger;
    }

    public async Task<int> ExecuteAsync(string extensionName, string[] args)
    {
        var extensionPath = FindExtension(extensionName);
        if (extensionPath is null)
        {
            ErrorConsole.Error($"Extension 'redmine-{extensionName}' not found.");
            return 1;
        }

        var startInfo = CreateStartInfo(extensionPath, args);
        var config = await _configService.LoadConfigAsync();
        SetEnvironment(startInfo, await _configService.GetActiveProfileAsync(), config);

        try
        {
            _logger.LogDebug("Executing extension: {ExtensionPath}", extensionPath);
            using var process = Process.Start(startInfo)!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute extension: {ExtensionPath}", extensionPath);
            ErrorConsole.Error($"Failed to execute extension '{extensionPath}': {ex.Message}");
            return 1;
        }
    }

    public virtual string? FindExtension(string name) =>
        GetSearchPaths()
            .SelectMany(directory => _executableSuffixes.Select(suffix => Path.Combine(directory, $"redmine-{name}{suffix}")))
            .FirstOrDefault(IsExecutable);

    public IEnumerable<string> ListExtensions() =>
        GetSearchPaths()
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.GetFiles(directory, "redmine-*"))
            .Where(file => _executableSuffixes.Contains(Path.GetExtension(file).ToLowerInvariant()) && IsExecutable(file))
            .Select(file => Path.GetFileNameWithoutExtension(file)["redmine-".Length..])
            .Distinct()
            .Order();

    internal static ProcessStartInfo CreateStartInfo(string extensionPath, string[] args)
    {
        if (OperatingSystem.IsWindows() && Path.GetExtension(extensionPath).ToLowerInvariant() is ".cmd" or ".bat")
        {
            return new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                BatchCommandLine.Build(extensionPath, args))
            {
                UseShellExecute = false
            };
        }

        return new ProcessStartInfo(extensionPath, args) { UseShellExecute = false };
    }

    private void SetEnvironment(ProcessStartInfo startInfo, Profile? profile, Config? config)
    {
        var environment = startInfo.Environment;
        environment[ConfigPaths.EnvironmentVariable] = ConfigPaths.Directory;

        if (profile is null)
            return;

        environment["REDMINE_URL"] = profile.Url;
        environment["REDMINE_TIME_FORMAT"] = !string.IsNullOrWhiteSpace(config?.Preferences?.Time?.Format)
            ? config.Preferences.Time.Format
            : profile.TimeFormat.ToString();
        environment["REDMINE_OUTPUT_FORMAT"] = !string.IsNullOrWhiteSpace(config?.Preferences?.DefaultFormat)
            ? config.Preferences.DefaultFormat
            : profile.OutputFormat;

        if (!string.IsNullOrEmpty(profile.UserName))
            environment["REDMINE_USER"] = profile.UserName;

        if (!string.IsNullOrEmpty(profile.DefaultProject))
            environment["REDMINE_PROJECT"] = profile.DefaultProject;

        try
        {
            if (_credentialService.Resolve(profile) is { } apiKey)
                environment[CredentialService.EnvironmentVariable] = apiKey.Value;
        }
        catch (ApiKeyStoreException ex)
        {
            // API キーを使わない拡張機能もあるため、実行は続ける
            ErrorConsole.Warning($"Running the extension without {CredentialService.EnvironmentVariable}. {ex.Message}");
        }
    }

    private static bool IsExecutable(string path) =>
        File.Exists(path) &&
        (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0);

    private static IEnumerable<string> GetSearchPaths()
    {
        // 1. ユーザーの拡張機能ディレクトリ
        yield return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "redmine", "extensions")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "redmine", "extensions");

        // 2. redmine の実行ファイルと同じディレクトリ
        yield return AppContext.BaseDirectory;

        // 3. PATH
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return directory;
    }
}
