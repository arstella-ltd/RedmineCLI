using System.CommandLine;
using System.Globalization;
using System.IO.Abstractions;
using System.Linq;
using System.Reflection;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

using RedmineCLI.ApiClient;
using RedmineCLI.Commands;
using RedmineCLI.Credentials;
using RedmineCLI.Extensions;
using RedmineCLI.Formatters;
using RedmineCLI.Services;
using RedmineCLI.Utils;

using Spectre.Console;

namespace RedmineCLI;

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        // DI コンテナーとコマンドを組み立てずに答える
        if (args is ["--version"])
        {
            Console.WriteLine(typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
            return 0;
        }

        using var consoleOutput = new Utf8ConsoleOutput();

        // Force English locale for System.CommandLine messages
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        // 各コマンドは Environment.ExitCode に結果を入れ、Main がそれを終了コードとして返す
        Environment.ExitCode = 0;
        var isVerbose = args.Contains("--verbose");

        // Create service collection and configure DI
        var services = new ServiceCollection();
        ConfigureServices(services, isVerbose);

        // 破棄時に、未出力のログが書き出される
        await using var serviceProvider = services.BuildServiceProvider();

        // Create root command
        var rootCommand = new RootCommand("A GitHub CLI-like tool for managing Redmine tickets");

        // Configure commands
        var configService = serviceProvider.GetRequiredService<IConfigService>();
        var apiClient = serviceProvider.GetRequiredService<IRedmineApiClient>();
        var redmineService = serviceProvider.GetRequiredService<IRedmineService>();
        var authLogger = serviceProvider.GetRequiredService<ILogger<AuthCommand>>();
        var issueLogger = serviceProvider.GetRequiredService<ILogger<IssueCommand>>();
        var tableFormatter = serviceProvider.GetRequiredService<ITableFormatter>();
        var jsonFormatter = serviceProvider.GetRequiredService<IJsonFormatter>();
        var licenseHelper = serviceProvider.GetRequiredService<ILicenseHelper>();

        var authCommand = AuthCommand.Create(configService, redmineService, serviceProvider.GetRequiredService<ICredentialService>(), authLogger);
        var issueCommand = IssueCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, issueLogger);
        var configLogger = serviceProvider.GetRequiredService<ILogger<ConfigCommand>>();
        var configCommand = ConfigCommand.Create(configService, configLogger);
        var fileSystem = serviceProvider.GetRequiredService<IFileSystem>();
        var attachmentCommand = new AttachmentCommand().CreateCommand(configService, redmineService, tableFormatter, jsonFormatter, fileSystem);
        var llmsLogger = serviceProvider.GetRequiredService<ILogger<LlmsCommand>>();
        var userLogger = serviceProvider.GetRequiredService<ILogger<UserCommand>>();
        var projectLogger = serviceProvider.GetRequiredService<ILogger<ProjectCommand>>();
        var statusLogger = serviceProvider.GetRequiredService<ILogger<StatusCommand>>();
        var priorityLogger = serviceProvider.GetRequiredService<ILogger<PriorityCommand>>();
        var versionLogger = serviceProvider.GetRequiredService<ILogger<VersionCommand>>();

        var userCommand = UserCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, userLogger);
        var projectCommand = ProjectCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, projectLogger);
        var statusCommand = StatusCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, statusLogger);
        var priorityCommand = PriorityCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, priorityLogger);
        var versionCommand = VersionCommand.Create(redmineService, configService, tableFormatter, jsonFormatter, versionLogger);

        rootCommand.Add(authCommand);
        rootCommand.Add(issueCommand);
        rootCommand.Add(configCommand);
        rootCommand.Add(attachmentCommand);
        rootCommand.Add(userCommand);
        rootCommand.Add(projectCommand);
        rootCommand.Add(statusCommand);
        rootCommand.Add(priorityCommand);
        rootCommand.Add(versionCommand);

        // Add llms command after all other commands are added so it can access them
        var llmsCommand = LlmsCommand.Create(llmsLogger, rootCommand);
        rootCommand.Add(llmsCommand);

        // Add global options
        // Note: Built-in --version option is provided by System.CommandLine

        // Add license option
        var licenseOption = new Option<bool>("--license");
        licenseOption.Description = "Show license information";
        rootCommand.Add(licenseOption);

        // Add verbose option
        var verboseOption = new Option<bool>("--verbose");
        verboseOption.Description = "Show detailed error information including stack traces";
        verboseOption.Recursive = true;
        rootCommand.Add(verboseOption);

        // Get error message service
        var errorMessageService = serviceProvider.GetRequiredService<IErrorMessageService>();

        // Create and use CLI configuration
        var config = new CommandLineConfiguration(rootCommand)
        {
            // Disable response file processing to allow @me syntax
            ResponseFileTokenReplacer = null,
            // 例外は下の catch で利用者向けのメッセージに変換する
            EnableDefaultExceptionHandler = false
        };

        // Add root command action to handle global options
        rootCommand.SetAction(async (parseResult) =>
        {
            if (parseResult.GetValue(licenseOption))
            {
                var licenses = await licenseHelper.GetLicenseInfoAsync();

                // Display main license info with Spectre.Console styling
                var mainPanel = new Panel($"[bold green]{licenses["RedmineCLI"].Name}[/] - [cyan]{licenses["RedmineCLI"].License.Split('\n')[0]}[/]\n\n[dim]Copyright (c) 2025 Arstella ltd.[/]")
                    .Header("[bold yellow]License Information[/]")
                    .Border(BoxBorder.Rounded);

                AnsiConsole.Write(mainPanel);
                AnsiConsole.WriteLine();

                // Display third-party licenses in a table
                var table = new Table()
                    .Title("[bold blue]Third-party Dependencies[/]")
                    .Border(TableBorder.Rounded)
                    .BorderColor(Color.Grey);

                table.AddColumn("[bold]Library[/]");
                table.AddColumn("[bold]Version[/]");
                table.AddColumn("[bold]License[/]");
                table.AddColumn("[bold]Project URL[/]");

                foreach (var license in licenses.Where(l => l.Key != "RedmineCLI"))
                {
                    table.AddRow(
                        $"[green]{license.Value.Name}[/]",
                        $"[cyan]{license.Value.Version}[/]",
                        $"[yellow]{license.Value.License.Split('\n')[0]}[/]",
                        $"[link]{license.Value.ProjectUrl}[/]"
                    );
                }

                AnsiConsole.Write(table);
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[dim]See THIRD-PARTY-NOTICES.txt for full license texts.[/]");

                Environment.ExitCode = 0;
                return;
            }

            // Show help when no arguments are provided
            if (parseResult.CommandResult.Command == rootCommand &&
                parseResult.Tokens.Count == 0)
            {
                // Create a new parse result with --help to trigger help display
                var helpArgs = new[] { "--help" };
                config.InvokeAsync(helpArgs).Wait();
                Environment.ExitCode = 0;
                return;
            }

            // Default action - no specific handling needed
        });

        // Parse and execute with exception handling
        try
        {
            // Check if the first argument might be an extension command
            if (args.Length > 0 && !args[0].StartsWith("-") && !args[0].StartsWith("--"))
            {
                // Check if this is a known command
                var knownCommands = rootCommand.Subcommands.Select(c => c.Name).ToHashSet();
                if (!knownCommands.Contains(args[0]))
                {
                    // Try to execute as an extension
                    var extensionExecutor = serviceProvider.GetRequiredService<IExtensionExecutor>();
                    var extensionPath = extensionExecutor.FindExtension(args[0]);
                    if (extensionPath != null)
                    {
                        // Found extension, execute it
                        // コードページは子プロセスに引き継がれるため、先に元へ戻す
                        consoleOutput.Dispose();
                        var extensionArgs = args.Skip(1).ToArray();
                        return await extensionExecutor.ExecuteAsync(args[0], extensionArgs);
                    }
                }
            }

            var parseExitCode = await config.InvokeAsync(args);
            return parseExitCode != 0 ? parseExitCode : Environment.ExitCode;
        }
        catch (Exception ex)
        {
            var (message, suggestion) = errorMessageService.GetUserFriendlyMessage(ex);

            ErrorConsole.Error(message);
            if (!string.IsNullOrEmpty(suggestion))
            {
                ErrorConsole.Hint(suggestion);
            }

            if (isVerbose)
            {
                Console.Error.WriteLine(SecretRedactor.Redact(TerminalText.Sanitize(ex.ToString())));
            }

            return 1;
        }
    }

    private static void ConfigureServices(IServiceCollection services, bool isVerbose = false)
    {
        // Logging
        services.AddLogging(builder =>
        {
            // 標準出力はコマンドの結果だけにするため、ログはすべて標準エラー出力へ書く
            builder.AddConsole(options =>
            {
                options.LogToStandardErrorThreshold = LogLevel.Trace;
                options.FormatterName = RedactingConsoleFormatter.FormatterName;
            });
            builder.Services.AddSingleton<ConsoleFormatter, RedactingConsoleFormatter>();

            // 利用者向けのエラーは ErrorConsole が表示するため、ログは --verbose の場合だけ出す
            builder.SetMinimumLevel(isVerbose ? LogLevel.Debug : LogLevel.None);

            // リクエストヘッダーを含みうるログは --verbose でも出さない
            builder.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        });

        // Configuration services
        services.AddSingleton<IConfigService, ConfigService>();
        services.AddSingleton<ICredentialService>(_ => new CredentialService());

        // Redmine API Client
        services.AddHttpClient<IRedmineApiClient, RedmineApiClient>()
            .ConfigurePrimaryHttpMessageHandler(RedmineConnection.CreateHandler);

        // Redmine Service
        services.AddScoped<IRedmineService, RedmineService>();

        // Utils
        services.AddSingleton<ITimeHelper, TimeHelper>();

        // Formatters
        services.AddScoped<ITableFormatter, TableFormatter>();
        services.AddSingleton<IJsonFormatter, JsonFormatter>();

        // License Helper
        services.AddSingleton<ILicenseHelper, LicenseHelper>();

        // File System
        services.AddSingleton<IFileSystem, FileSystem>();

        // Error Message Service
        services.AddSingleton<IErrorMessageService, ErrorMessageService>();

        // Extension Support
        services.AddSingleton<IExtensionExecutor, ExtensionExecutor>();
    }
}
