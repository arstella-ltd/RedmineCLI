using System.Threading;
using System.Threading.Tasks;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using RedmineCLI.Commands;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Tests.TestInfrastructure;

using Xunit;

namespace RedmineCLI.Tests.Commands;

[Collection("AnsiConsole")]
public class ConfigCommandTests
{
    private readonly IConfigService _configService;
    private readonly ILogger<ConfigCommand> _logger;
    private readonly ConfigCommand _command;
    private readonly AnsiConsoleTestFixture _consoleFixture;

    public ConfigCommandTests()
    {
        _configService = Substitute.For<IConfigService>();
        _logger = Substitute.For<ILogger<ConfigCommand>>();
        _command = new ConfigCommand(_configService, _logger);
        _consoleFixture = new AnsiConsoleTestFixture();
    }

    [Fact]
    public async Task SetAsync_Should_UpdateTimeFormat_WhenValidValue()
    {
        var config = CreateDefaultConfig();
        _configService.LoadConfigAsync().Returns(Task.FromResult(config));

        var (exitCode, output) = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            var code = await _command.SetAsync("time.format", "absolute", CancellationToken.None);
            return (code, console.Output.ToString());
        });

        exitCode.Should().Be(0);
        config.Preferences.Time.Format.Should().Be("absolute");
        await _configService.Received(1).SaveConfigAsync(config);
        output.Should().Contain("Configuration updated");
    }

    [Fact]
    public async Task SetAsync_Should_ReturnError_WhenKeyUnknown()
    {
        var config = CreateDefaultConfig();
        _configService.LoadConfigAsync().Returns(Task.FromResult(config));

        var (exitCode, output) = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            var code = await _command.SetAsync("unknown.key", "value", CancellationToken.None);
            return (code, console.Output.ToString());
        });

        exitCode.Should().Be(1);
        await _configService.DidNotReceive().SaveConfigAsync(Arg.Any<Config>());
        output.Should().Contain("Unknown configuration key");
    }

    [Fact]
    public async Task GetAsync_Should_WriteValue_WhenKeyExists()
    {
        var config = CreateDefaultConfig();
        config.Preferences.Time.Format = "utc";
        _configService.LoadConfigAsync().Returns(Task.FromResult(config));

        var (exitCode, output) = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            var code = await _command.GetAsync("time.format", CancellationToken.None);
            return (code, console.Output.ToString());
        });

        exitCode.Should().Be(0);
        output.Should().Contain("utc");
    }

    [Fact]
    public async Task GetAsync_Should_ReturnError_WhenKeyUnknown()
    {
        var config = CreateDefaultConfig();
        _configService.LoadConfigAsync().Returns(Task.FromResult(config));

        var (exitCode, output) = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            var code = await _command.GetAsync("missing.key", CancellationToken.None);
            return (code, console.Output.ToString());
        });

        exitCode.Should().Be(1);
        output.Should().Contain("Unknown configuration key");
    }

    [Fact]
    public async Task ListAsync_Should_DisplayConfigurationTable()
    {
        var config = CreateDefaultConfig();
        config.Preferences.Editor = "vim";
        config.Preferences.Time.Timezone = "Asia/Tokyo";
        _configService.LoadConfigAsync().Returns(Task.FromResult(config));

        var (exitCode, output) = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            var code = await _command.ListAsync(CancellationToken.None);
            return (code, console.Output.ToString());
        });

        exitCode.Should().Be(0);
        output.Should().Contain("Configuration Settings");
        output.Should().ContainAll("time_format", "output_format", "page_size", "default_project", "current_profile");
        output.Should().Contain("Asia/Tokyo");
    }

    [Theory]
    [InlineData("time_format", "UTC", "utc")]
    [InlineData("time.format", "utc", "utc")]
    [InlineData("output_format", "json", "json")]
    [InlineData("defaultformat", "json", "json")]
    [InlineData("page_size", "50", "50")]
    [InlineData("pagesize", "50", "50")]
    [InlineData("default_project", "main", "main")]
    [InlineData("current_profile", "work", "work")]
    [InlineData("editor", "[vim]", "[vim]")]
    public async Task GetAsync_Should_ReturnValueThatWasSet(string key, string value, string expected)
    {
        var config = CreateDefaultConfig();
        config.Profiles["work"] = new Profile { Name = "work" };
        _configService.LoadConfigAsync().Returns(config);

        var output = await _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            (await _command.SetAsync(key, value, CancellationToken.None)).Should().Be(0);
            var start = console.Output.Length;
            (await _command.GetAsync(key, CancellationToken.None)).Should().Be(0);
            return console.Output[start..];
        });

        output.Trim().Should().Be(expected);
    }

    [Theory]
    [InlineData("time_format", "local")]
    [InlineData("output_format", "xml")]
    [InlineData("page_size", "0")]
    [InlineData("page_size", "101")]
    [InlineData("current_profile", "missing")]
    public async Task SetAsync_Should_NotSave_When_ValueIsInvalid(string key, string value)
    {
        _configService.LoadConfigAsync().Returns(CreateDefaultConfig());

        var exitCode = await _consoleFixture.ExecuteWithTestConsoleAsync(_ => _command.SetAsync(key, value, CancellationToken.None));

        exitCode.Should().Be(1);
        await _configService.DidNotReceive().SaveConfigAsync(Arg.Any<Config>());
    }

    [Fact]
    public async Task GetAsync_Should_Succeed_When_KnownKeyIsNotSet()
    {
        _configService.LoadConfigAsync().Returns(CreateDefaultConfig());

        (await _consoleFixture.ExecuteWithTestConsoleAsync(_ => _command.GetAsync("default_project", CancellationToken.None))).Should().Be(0);
    }

    private static Config CreateDefaultConfig()
    {
        var config = new Config
        {
            CurrentProfile = "default",
            Preferences = new Preferences
            {
                DefaultFormat = "table",
                PageSize = 20,
                Editor = null,
                Time = new TimeSettings
                {
                    Format = "relative",
                    Timezone = "system"
                }
            }
        };

        config.Profiles["default"] = new Profile
        {
            Name = "default",
            Url = "https://example.com"
        };

        return config;
    }
}
