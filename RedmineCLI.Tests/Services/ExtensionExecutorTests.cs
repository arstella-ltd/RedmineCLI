using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Extensions;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Tests.TestInfrastructure;

namespace RedmineCLI.Tests.Services;

/// <summary>
/// 実際に拡張機能のスクリプトを起動し、引数と環境変数が届くことを確かめる
/// </summary>
[Collection("AnsiConsole")]
public sealed class ExtensionExecutorTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("redmine ext ").FullName;
    private readonly string _name = $"test{Guid.NewGuid():N}";
    private readonly EnvironmentVariableScope _path;
    private readonly EnvironmentVariableScope _apiKey = new("REDMINE_API_KEY", null);
    private readonly IConfigService _configService = Substitute.For<IConfigService>();
    private readonly ICredentialService _credentialService = Substitute.For<ICredentialService>();
    private readonly ExtensionExecutor _executor;

    public ExtensionExecutorTests()
    {
        _path = new EnvironmentVariableScope("PATH", _directory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        _executor = new ExtensionExecutor(_configService, _credentialService, Substitute.For<ILogger<ExtensionExecutor>>());
    }

    public void Dispose()
    {
        _path.Dispose();
        _apiKey.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private string OutputPath => Path.Combine(_directory, "out.txt");

    private void WriteExtension(string windowsBody, string unixBody)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(_directory, $"redmine-{_name}.cmd"), $"@echo off\r\n{windowsBody}\r\n");
            return;
        }

        var path = Path.Combine(_directory, $"redmine-{_name}");
        File.WriteAllText(path, $"#!/bin/sh\n{unixBody}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("two words")]
    [InlineData("a&echo injected")]
    [InlineData("100%PATH%")]
    [InlineData("^caret|pipe>file")]
    [InlineData("!bang!")]
    public async Task Execute_Should_PassArgumentUnchanged(string argument)
    {
        // Arrange
        WriteExtension("""(set /p "=[%~1][%~2]" <nul) >"%~dp0out.txt" """, """printf '[%s][%s]' "$1" "$2" > "$(dirname "$0")/out.txt" """);

        // Act
        var result = await _executor.ExecuteAsync(_name, [argument, "next"]);

        // Assert
        result.Should().BeOneOf(0, 1); // set /p は入力が空だと 1 を返す
        (await File.ReadAllTextAsync(OutputPath)).Should().Be($"[{argument}][next]");
    }

    [Theory]
    [InlineData("say \"hi there\"")]
    [InlineData("dir with space\\")]
    [InlineData("")]
    public void CreateStartInfo_Should_UseArgumentList_When_ExtensionIsExecutable(string argument)
    {
        var startInfo = ExtensionExecutor.CreateStartInfo(Path.Combine(_directory, "redmine-x.exe"), ["a", argument]);

        startInfo.ArgumentList.Should().Equal("a", argument);
        startInfo.Arguments.Should().BeEmpty();
    }

    [WindowsFact]
    public void CreateStartInfo_Should_RejectLineBreaks_When_ExtensionIsBatchFile()
    {
        var act = () => ExtensionExecutor.CreateStartInfo(Path.Combine(_directory, "redmine-x.cmd"), ["a\nb"]);

        act.Should().Throw<ValidationException>();
    }

    [Fact]
    public async Task Execute_Should_PassProfileAsEnvironmentVariables()
    {
        // Arrange
        var profile = new Profile
        {
            Name = "work",
            Url = "https://example.com/redmine",
            UserName = "jdoe",
            DefaultProject = "main",
            TimeFormat = TimeFormat.Absolute,
            OutputFormat = "json"
        };
        _configService.GetActiveProfileAsync().Returns(profile);
        _credentialService.Resolve(profile).Returns(new ResolvedApiKey("secret", ApiKeySource.Keyring));
        using var _ = new EnvironmentVariableScope("REDMINE_CONFIG_DIR", _directory);
        WriteExtension("set REDMINE_>\"%~dp0out.txt\"", "env | grep ^REDMINE_ > \"$(dirname \"$0\")/out.txt\"");

        // Act
        await _executor.ExecuteAsync(_name, []);

        // Assert
        (await File.ReadAllLinesAsync(OutputPath)).Should().BeEquivalentTo(
            "REDMINE_URL=https://example.com/redmine",
            "REDMINE_API_KEY=secret",
            "REDMINE_USER=jdoe",
            "REDMINE_PROJECT=main",
            "REDMINE_TIME_FORMAT=Absolute",
            "REDMINE_OUTPUT_FORMAT=json",
            $"REDMINE_CONFIG_DIR={_directory}");
    }

    [Fact]
    public async Task Execute_Should_PreferTopLevelConfigPreferences_Over_ProfileDefaults()
    {
        // Arrange
        var profile = new Profile
        {
            Name = "work",
            Url = "https://example.com/redmine",
            TimeFormat = TimeFormat.Relative,
            OutputFormat = "table"
        };
        var config = new Config
        {
            CurrentProfile = "work",
            Profiles = new Dictionary<string, Profile> { ["work"] = profile },
            Preferences = new Preferences
            {
                DefaultFormat = "json",
                Time = new TimeSettings { Format = "utc" }
            }
        };
        _configService.LoadConfigAsync().Returns(config);
        _configService.GetActiveProfileAsync().Returns(profile);
        _credentialService.Resolve(profile).Returns(new ResolvedApiKey("secret", ApiKeySource.Keyring));
        using var _ = new EnvironmentVariableScope("REDMINE_CONFIG_DIR", _directory);
        WriteExtension("set REDMINE_>\"%~dp0out.txt\"", "env | grep ^REDMINE_ > \"$(dirname \"$0\")/out.txt\"");

        // Act
        await _executor.ExecuteAsync(_name, []);

        // Assert
        (await File.ReadAllLinesAsync(OutputPath)).Should().Contain("REDMINE_TIME_FORMAT=utc");
        (await File.ReadAllLinesAsync(OutputPath)).Should().Contain("REDMINE_OUTPUT_FORMAT=json");
    }

    [Fact]
    public async Task Execute_Should_RunAndReturnExitCode_When_KeyringIsUnavailable()
    {
        _configService.GetActiveProfileAsync().Returns(new Profile { Name = "work", Url = "https://example.com" });
        _credentialService.Resolve(Arg.Any<Profile>()).Returns(_ => throw new ApiKeyStoreException("locked"));
        WriteExtension("exit /b 7", "exit 7");

        (await _executor.ExecuteAsync(_name, [])).Should().Be(7);
    }

    [Fact]
    public async Task Execute_Should_ReturnError_When_ExtensionNotFound()
    {
        _executor.FindExtension(_name).Should().BeNull();
        (await _executor.ExecuteAsync(_name, [])).Should().Be(1);
    }

    [Fact]
    public void ListExtensions_Should_IncludeExtensionOnPath()
    {
        WriteExtension("exit /b 0", "exit 0");

        _executor.ListExtensions().Should().Contain(_name);
    }
}
