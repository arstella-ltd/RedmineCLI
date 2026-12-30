using System.CommandLine;

using Microsoft.Extensions.Logging;

using RedmineCLI.Credentials;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Utils;

using Spectre.Console;

using Profile = RedmineCLI.Models.Profile;

namespace RedmineCLI.Commands;

public class AuthCommand
{
    private const string DefaultProfileName = "default";

    private readonly IConfigService _configService;
    private readonly IRedmineService _redmineService;
    private readonly ICredentialService _credentialService;
    private readonly ILogger<AuthCommand> _logger;

    public AuthCommand(
        IConfigService configService,
        IRedmineService redmineService,
        ICredentialService credentialService,
        ILogger<AuthCommand> logger)
    {
        _configService = configService;
        _redmineService = redmineService;
        _credentialService = credentialService;
        _logger = logger;
    }

    public static Command Create(
        IConfigService configService,
        IRedmineService redmineService,
        ICredentialService credentialService,
        ILogger<AuthCommand> logger)
    {
        var authCommand = new AuthCommand(configService, redmineService, credentialService, logger);

        var command = new Command("auth", "Authenticate with Redmine server");

        // Login subcommand
        var loginCommand = new Command("login", "Login to Redmine server");
        var urlOption = new Option<string?>("--url") { Description = "Redmine server URL" };
        var loginProfileOption = new Option<string?>("--profile") { Description = "Profile name (default: \"default\")" };
        var withTokenOption = new Option<bool>("--with-token") { Description = "Read the API key from standard input" };
        var insecureStorageOption = new Option<bool>("--insecure-storage")
        {
            Description = "Save the API key in plain text to credentials.yml instead of the OS keyring"
        };
        // 引数はプロセス一覧やシェル履歴に残るため、ヘルプには出さず既存の利用者のためだけに残す
        var apiKeyOption = new Option<string?>("--api-key")
        {
            Description = "Redmine API key (visible to other processes; prefer --with-token)",
            Hidden = true
        };

        loginCommand.Add(urlOption);
        loginCommand.Add(loginProfileOption);
        loginCommand.Add(withTokenOption);
        loginCommand.Add(insecureStorageOption);
        loginCommand.Add(apiKeyOption);

        loginCommand.SetAction(async (parseResult) =>
        {
            Environment.ExitCode = await authCommand.LoginAsync(new AuthLoginOptions
            {
                Url = parseResult.GetValue(urlOption),
                ProfileName = parseResult.GetValue(loginProfileOption),
                WithToken = parseResult.GetValue(withTokenOption),
                InsecureStorage = parseResult.GetValue(insecureStorageOption),
                ApiKey = parseResult.GetValue(apiKeyOption)
            });
        });

        // Status subcommand
        var statusCommand = new Command("status", "Show authentication status");
        statusCommand.SetAction(async (_) =>
        {
            Environment.ExitCode = await authCommand.StatusAsync();
        });

        // Logout subcommand
        var logoutCommand = new Command("logout", "Remove the stored API key");
        var logoutProfileOption = new Option<string?>("--profile") { Description = "Profile name (default: the active profile)" };
        logoutCommand.Add(logoutProfileOption);
        logoutCommand.SetAction(async (parseResult) =>
        {
            Environment.ExitCode = await authCommand.LogoutAsync(parseResult.GetValue(logoutProfileOption));
        });

        command.Add(loginCommand);
        command.Add(statusCommand);
        command.Add(logoutCommand);

        return command;
    }

    public async Task<int> LoginAsync(AuthLoginOptions options)
    {
        try
        {
            if (options.WithToken && options.ApiKey != null)
            {
                ErrorConsole.Error("Cannot use both --with-token and --api-key.");
                return 1;
            }

            var config = await _configService.LoadConfigAsync();
            var interactive = !options.WithToken && !Console.IsInputRedirected;
            var promptForSetup = interactive && string.IsNullOrEmpty(options.Url);

            if (promptForSetup)
            {
                AnsiConsole.MarkupLine("[bold cyan]Redmine CLI Authentication Setup[/]");
                AnsiConsole.WriteLine();
            }

            var urlInput = promptForSetup ? PromptForUrl() : options.Url;
            if (string.IsNullOrEmpty(urlInput))
            {
                ErrorConsole.Error("--url is required when the input is not interactive.");
                return 1;
            }

            if (!RedmineUrl.TryNormalize(urlInput, out var url, out var urlError))
            {
                ErrorConsole.Error(urlError);
                return 1;
            }

            var apiKey = await ReadApiKeyAsync(options, interactive);
            if (string.IsNullOrEmpty(apiKey))
            {
                ErrorConsole.Error("API key cannot be empty. Pipe it to 'redmine auth login --with-token', or run the command in a terminal.");
                return 1;
            }

            CredentialService.EnsureValid(apiKey);

            var profileName = !string.IsNullOrWhiteSpace(options.ProfileName) ? options.ProfileName
                : promptForSetup ? AnsiConsole.Prompt(new TextPrompt<string>("Enter profile name:").DefaultValue(DefaultProfileName))
                : DefaultProfileName;

            User user;
            try
            {
                user = await _redmineService.GetCurrentUserAsync(url, apiKey);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Connection check failed for {Url}", url);
                ErrorConsole.Error($"Failed to connect to Redmine server. Please check your URL and API key. ({ex.Message})");
                return 1;
            }

            await SaveLoginAsync(config, profileName, url, apiKey, user, options.InsecureStorage ? AuthStorage.File : AuthStorage.Keyring);

            DisplaySuccess("Successfully authenticated with Redmine server");
            AnsiConsole.MarkupLine($"Profile '[cyan]{TerminalText.Escape(profileName)}[/]' has been configured");
            AnsiConsole.MarkupLine($"Server URL: [yellow]{TerminalText.Escape(url)}[/]");
            AnsiConsole.MarkupLine(options.InsecureStorage
                ? "API key saved in plain text to credentials.yml"
                : "API key saved to the OS keyring");

            WarnIfEnvironmentOverrides();
            return 0;
        }
        catch (ApiKeyStoreException ex)
        {
            DisplayStoreError(ex);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during login process");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// API キー、プロファイルの順に保存し、両方に成功してから以前のキーを消す。
    /// 途中で失敗しても、以前のプロファイルは以前のキーのまま使える。既存プロファイルの他の設定は残す。
    /// </summary>
    private async Task SaveLoginAsync(Config config, string profileName, string url, string apiKey, User user, AuthStorage storage)
    {
        var previous = config.Profiles.GetValueOrDefault(profileName);
        var profile = new Profile
        {
            Name = profileName,
            Url = url,
            AuthStorage = storage,
            UserName = string.IsNullOrEmpty(user.Login) ? user.DisplayName : user.Login,
            DefaultProject = previous?.DefaultProject,
            TimeFormat = previous?.TimeFormat ?? TimeFormat.Relative,
            OutputFormat = previous?.OutputFormat ?? "table",
            Preferences = previous?.Preferences
        };

        var hasPreviousKey = RedmineUrl.TryNormalize(previous?.Url, out var previousUrl, out _);
        var overwritesPreviousKey = hasPreviousKey && previousUrl == url && previous!.AuthStorage == storage;

        _credentialService.Store(profile, apiKey);

        config.Profiles[profileName] = profile;
        config.CurrentProfile = profileName;
        try
        {
            await _configService.SaveConfigAsync(config);
        }
        catch when (!overwritesPreviousKey)
        {
            DeleteUnusedKey(profile);
            throw;
        }

        // 接続先か保存先が変わると、以前のキーは参照されないまま残る
        if (hasPreviousKey && !overwritesPreviousKey)
        {
            DeleteUnusedKey(previous!);
        }
    }

    private void DeleteUnusedKey(Profile profile)
    {
        try
        {
            _credentialService.Delete(profile);
        }
        catch (Exception ex)
        {
            ErrorConsole.Warning($"Could not remove the unused API key for {profile.Url}. {ex.Message}");
        }
    }

    public async Task<int> StatusAsync()
    {
        try
        {
            var profile = await _configService.GetActiveProfileAsync();

            if (profile == null || string.IsNullOrEmpty(profile.Url))
            {
                ErrorConsole.Error("Not authenticated. Run 'redmine auth login' to authenticate.");
                return 1;
            }

            var apiKey = _credentialService.Resolve(profile);

            AnsiConsole.MarkupLine("[bold]Authentication Status[/]");
            AnsiConsole.WriteLine();

            var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
            grid.AddRow("Profile:", $"[cyan]{TerminalText.Escape(profile.Name)}[/]");
            grid.AddRow("Server URL:", $"[yellow]{TerminalText.Escape(profile.Url)}[/]");
            grid.AddRow("Auth source:", apiKey?.Source.ToString().ToLowerInvariant() ?? "none");

            if (!string.IsNullOrEmpty(profile.DefaultProject))
            {
                grid.AddRow("Default project:", $"[green]{TerminalText.Escape(profile.DefaultProject)}[/]");
            }

            AnsiConsole.Write(grid);
            AnsiConsole.WriteLine();

            if (apiKey == null)
            {
                ErrorConsole.Error($"No API key found for profile '{profile.Name}'. " +
                                   $"Run 'redmine auth login' or set {CredentialService.EnvironmentVariable}.");
                return 1;
            }

            try
            {
                var user = await _redmineService.GetCurrentUserAsync();
                DisplaySuccess($"Connection successful (logged in as {TerminalText.Escape(user.DisplayName)})");
                return 0;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Connection check failed");
                ErrorConsole.Error($"Connection failed. Please check your credentials or run 'redmine auth login' again. ({ex.Message})");
                return 1;
            }
        }
        catch (ApiKeyStoreException ex)
        {
            DisplayStoreError(ex);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking authentication status");
            ErrorConsole.Error($"Failed to check authentication status: {ex.Message}");
            return 1;
        }
    }

    public async Task<int> LogoutAsync(string? profileName = null)
    {
        try
        {
            var config = await _configService.LoadConfigAsync();
            var name = string.IsNullOrEmpty(profileName) ? config.CurrentProfile : profileName;

            if (!config.Profiles.TryGetValue(name, out var profile))
            {
                ErrorConsole.Error($"Profile '{name}' not found.");
                return 1;
            }

            if (_credentialService.Delete(profile))
            {
                DisplaySuccess($"Logged out from profile '[cyan]{TerminalText.Escape(name)}[/]'");
            }
            else
            {
                AnsiConsole.MarkupLine($"No stored API key for profile '[cyan]{TerminalText.Escape(name)}[/]'");
            }

            WarnIfEnvironmentOverrides();
            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during logout");
            ErrorConsole.Error($"Failed to logout: {ex.Message}");
            return 1;
        }
    }

    private static async Task<string?> ReadApiKeyAsync(AuthLoginOptions options, bool interactive)
    {
        if (options.WithToken)
            return (await Console.In.ReadToEndAsync()).Trim();

        if (options.ApiKey != null)
        {
            ErrorConsole.Warning("--api-key exposes the key to the process list and shell history. Use --with-token instead.");
            return options.ApiKey.Trim();
        }

        if (!interactive)
            return null;

        return AnsiConsole.Prompt(
            new TextPrompt<string>("Enter your Redmine API key:")
                .Secret()
                .Validate(input => string.IsNullOrWhiteSpace(input)
                    ? ValidationResult.Error("[red]API key cannot be empty[/]")
                    : ValidationResult.Success())).Trim();
    }

    private static string PromptForUrl() =>
        AnsiConsole.Prompt(
            new TextPrompt<string>("Enter your Redmine server URL:")
                .Validate(input => RedmineUrl.TryNormalize(input, out _, out var error)
                    ? ValidationResult.Success()
                    : ValidationResult.Error($"[red]{TerminalText.Escape(error)}[/]")));

    private static void WarnIfEnvironmentOverrides()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CredentialService.EnvironmentVariable)))
        {
            ErrorConsole.Warning($"{CredentialService.EnvironmentVariable} is set and takes precedence over the stored API key.");
        }
    }

    private static void DisplayStoreError(ApiKeyStoreException ex)
    {
        ErrorConsole.Error(ex.Message);
        ErrorConsole.Hint($"Set {CredentialService.EnvironmentVariable}, or use 'redmine auth login --insecure-storage' to save the key in plain text.");
    }

    private static void DisplaySuccess(string markup) => AnsiConsole.MarkupLine($"[green]✓[/] {markup}");
}
