using System.CommandLine;

using Microsoft.Extensions.Logging;

using RedmineCLI.Services;
using RedmineCLI.Utils;

using Spectre.Console;

namespace RedmineCLI.Commands;

public class ConfigCommand
{
    private readonly IConfigService _configService;
    private readonly ILogger<ConfigCommand> _logger;

    public ConfigCommand(IConfigService configService, ILogger<ConfigCommand> logger)
    {
        _configService = configService;
        _logger = logger;
    }

    public static Command Create(IConfigService configService, ILogger<ConfigCommand> logger)
    {
        var command = new Command("config", "Manage configuration");
        var configCommand = new ConfigCommand(configService, logger);

        // Set command
        var setCommand = new Command("set", "Set a configuration value");
        var keyArgument = new Argument<string>("key");
        keyArgument.Description = "Configuration key (e.g., time_format)";
        var valueArgument = new Argument<string>("value");
        valueArgument.Description = "Configuration value";

        setCommand.Add(keyArgument);
        setCommand.Add(valueArgument);

        setCommand.SetAction(async (parseResult) =>
        {
            var key = parseResult.GetValue(keyArgument);
            var value = parseResult.GetValue(valueArgument);

            if (key == null || value == null)
            {
                ErrorConsole.Error("Key and value are required");
                Environment.ExitCode = 1;
                return;
            }

            Environment.ExitCode = await configCommand.SetAsync(key, value, CancellationToken.None);
        });

        command.Add(setCommand);

        // Get command
        var getCommand = new Command("get", "Get a configuration value");
        var getKeyArgument = new Argument<string>("key");
        getKeyArgument.Description = "Configuration key";

        getCommand.Add(getKeyArgument);

        getCommand.SetAction(async (parseResult) =>
        {
            var key = parseResult.GetValue(getKeyArgument);

            if (key == null)
            {
                ErrorConsole.Error("Key is required");
                Environment.ExitCode = 1;
                return;
            }

            Environment.ExitCode = await configCommand.GetAsync(key, CancellationToken.None);
        });

        command.Add(getCommand);

        // List command
        var listCommand = new Command("list", "List all configuration values");

        listCommand.SetAction(async (_) =>
        {
            Environment.ExitCode = await configCommand.ListAsync(CancellationToken.None);
        });

        command.Add(listCommand);

        // Set default action to list when no subcommand is provided
        command.SetAction(async (_) =>
        {
            Environment.ExitCode = await configCommand.ListAsync(CancellationToken.None);
        });

        return command;
    }

    public async Task<int> SetAsync(string key, string value, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Setting configuration key: {Key} = {Value}", key, value);

            if (ConfigKey.Find(key) is not { } configKey)
            {
                DisplayUnknownKey(key);
                return 1;
            }

            var config = await _configService.LoadConfigAsync();
            configKey.Set(config, value);
            await _configService.SaveConfigAsync(config);
            AnsiConsole.MarkupLine($"[green]✓[/] Configuration updated: {Markup.Escape(configKey.Name)} = {Markup.Escape(value)}");

            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set configuration");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    public async Task<int> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Getting configuration key: {Key}", key);

            if (ConfigKey.Find(key) is not { } configKey)
            {
                DisplayUnknownKey(key);
                return 1;
            }

            AnsiConsole.WriteLine(configKey.Get(await _configService.LoadConfigAsync()) ?? string.Empty);
            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get configuration");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    public async Task<int> ListAsync(CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Listing all configuration values");

            var config = await _configService.LoadConfigAsync();

            AnsiConsole.MarkupLine("[bold]Configuration Settings:[/]");
            AnsiConsole.WriteLine();

            var table = new Table();
            table.AddColumn("Key");
            table.AddColumn("Value");

            foreach (var key in ConfigKey.All)
            {
                table.AddRow(key.Name, key.Get(config) is { } value ? Markup.Escape(value) : "[dim](not set)[/]");
            }

            AnsiConsole.Write(table);

            // Current profile info
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"[bold]Current Profile:[/] {Markup.Escape(config.CurrentProfile)}");

            if (config.Profiles.TryGetValue(config.CurrentProfile, out var profile))
            {
                AnsiConsole.MarkupLine($"[dim]Server URL: {Markup.Escape(profile.Url)}[/]");
            }

            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to list configuration");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    private static void DisplayUnknownKey(string key)
    {
        ErrorConsole.Error($"Unknown configuration key: {key}");
        ErrorConsole.Hint($"Available keys: {string.Join(", ", ConfigKey.All.Select(k => k.Name))}");
    }
}
