using System.Net;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;
using NSubstitute.ExceptionExtensions;

using RedmineCLI.Commands;
using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Tests.TestInfrastructure;

using Profile = RedmineCLI.Models.Profile;

namespace RedmineCLI.Tests.Commands;

[Collection("AnsiConsole")]
public sealed class AuthCommandTests : IDisposable
{
    private const string Url = "https://redmine.example.com/redmine";
    private const string Account = Url + "|default";
    private const string ApiKey = "test-api-key-12345";

    private readonly Config _config = new();
    private readonly IConfigService _configService = Substitute.For<IConfigService>();
    private readonly IRedmineService _redmineService = Substitute.For<IRedmineService>();
    private readonly InMemoryApiKeyStore _keyring = new();
    private readonly InMemoryApiKeyStore _file = new();
    private readonly AnsiConsoleTestFixture _consoleFixture = new();
    private readonly EnvironmentVariableScope _environment = new("REDMINE_API_KEY", null);
    private readonly TextReader _originalInput = Console.In;
    private readonly AuthCommand _authCommand;

    public AuthCommandTests()
    {
        _configService.LoadConfigAsync().Returns(_config);
        _configService.GetActiveProfileAsync().Returns(_ => _config.Profiles.GetValueOrDefault(_config.CurrentProfile));
        _redmineService.GetCurrentUserAsync(Url, ApiKey, Arg.Any<CancellationToken>())
            .Returns(new User { Id = 1, Login = "jdoe", FirstName = "Jane", LastName = "Doe" });
        _redmineService.GetCurrentUserAsync(Arg.Any<CancellationToken>())
            .Returns(new User { Id = 1, Login = "jdoe", FirstName = "Jane", LastName = "Doe" });

        _authCommand = new AuthCommand(
            _configService, _redmineService, new CredentialService(_keyring, _file), Substitute.For<ILogger<AuthCommand>>());
    }

    public void Dispose()
    {
        Console.SetIn(_originalInput);
        _environment.Dispose();
        _consoleFixture.Dispose();
    }

    #region Login

    [Fact]
    public async Task Login_Should_ReadKeyFromStdinAndSaveToKeyring_When_WithToken()
    {
        var (result, output) = await LoginWithTokenAsync(ApiKey + "\r\n", new() { Url = Url + "/", WithToken = true });

        result.Should().Be(0);
        _keyring.Keys.Should().Equal(new Dictionary<string, string> { [Account] = ApiKey });
        _file.Keys.Should().BeEmpty();
        _config.Profiles["default"].Should().BeEquivalentTo(new Profile { Name = "default", Url = Url, UserName = "jdoe" });
        await _configService.Received(1).SaveConfigAsync(_config);
        output.Should().NotContain(ApiKey);
    }

    [Fact]
    public async Task Login_Should_SaveToFile_Only_When_InsecureStorageIsRequested()
    {
        var (result, _) = await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true, InsecureStorage = true });

        result.Should().Be(0);
        _config.Profiles["default"].AuthStorage.Should().Be(AuthStorage.File);
        _file.Keys.Should().ContainKey(Account);
        _keyring.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task Login_Should_FailWithoutFallback_When_KeyringIsUnavailable()
    {
        _keyring.Failure = new ApiKeyStoreException("Keyring is locked.");

        var (result, output) = await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true });

        result.Should().Be(1);
        output.Should().Contain("Keyring is locked.").And.Contain("--insecure-storage");
        _file.Keys.Should().BeEmpty();
        await _configService.DidNotReceive().SaveConfigAsync(Arg.Any<Config>());
    }

    [Fact]
    public async Task Login_Should_NotSaveAnything_When_ServerRejectsTheKey()
    {
        _redmineService.GetCurrentUserAsync(Url, ApiKey, Arg.Any<CancellationToken>())
            .ThrowsAsync(new RedmineApiException((int)HttpStatusCode.Unauthorized, "Unauthorized"));

        var (result, output) = await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true });

        result.Should().Be(1);
        output.Should().Contain("Failed to connect").And.Contain("Unauthorized");
        _keyring.Keys.Should().BeEmpty();
        await _configService.DidNotReceive().SaveConfigAsync(Arg.Any<Config>());
    }

    [Theory]
    [InlineData("not-a-valid-url", ApiKey)]
    [InlineData("https://user:pass@example.com", ApiKey)]
    [InlineData(null, ApiKey)]
    [InlineData(Url, "")]
    [InlineData(Url, "has space")]
    public async Task Login_Should_RejectInvalidInputBeforeConnecting(string? url, string input)
    {
        var (result, _) = await LoginWithTokenAsync(input, new() { Url = url, WithToken = true });

        result.Should().Be(1);
        await _redmineService.DidNotReceive().GetCurrentUserAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Login_Should_KeepOtherSettingsAndRemoveOldKey_When_StorageChanges()
    {
        _config.Profiles["default"] = new Profile
        {
            Name = "default",
            Url = Url,
            AuthStorage = AuthStorage.File,
            DefaultProject = "main",
            TimeFormat = TimeFormat.Utc,
            OutputFormat = "json"
        };
        _file.Keys[Account] = "old-key";

        var (result, _) = await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true });

        result.Should().Be(0);
        _file.Keys.Should().BeEmpty();
        _config.Profiles["default"].Should().BeEquivalentTo(new Profile
        {
            Name = "default",
            Url = Url,
            UserName = "jdoe",
            DefaultProject = "main",
            TimeFormat = TimeFormat.Utc,
            OutputFormat = "json"
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_Should_KeepOldKeyForOldUrl_When_ConfigCannotBeSaved(bool insecureStorage)
    {
        const string oldUrl = "https://old.example.com";
        var store = insecureStorage ? _file : _keyring;
        store.Keys[oldUrl + "|default"] = "old-key";
        _config.Profiles["default"] = new Profile
        {
            Name = "default", Url = oldUrl, AuthStorage = insecureStorage ? AuthStorage.File : AuthStorage.Keyring
        };
        _configService.SaveConfigAsync(Arg.Any<Config>()).ThrowsAsync(new ValidationException("disk full"));

        var (result, output) = await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true, InsecureStorage = insecureStorage });

        result.Should().Be(1);
        output.Should().Contain("disk full");
        store.Keys.Should().Equal(new Dictionary<string, string> { [oldUrl + "|default"] = "old-key" });
    }

    [Fact]
    public async Task Login_Should_KeepNewKey_When_OnlyNotationOfUrlDiffers()
    {
        _config.Profiles["default"] = new Profile { Name = "default", Url = Url + "/" };
        _keyring.Keys[Account] = "old-key";

        (await LoginWithTokenAsync(ApiKey, new() { Url = Url, WithToken = true })).Result.Should().Be(0);

        _keyring.Keys.Should().Equal(new Dictionary<string, string> { [Account] = ApiKey });
    }

    #endregion

    #region Status

    [Theory]
    [InlineData(AuthStorage.Keyring, null, "keyring")]
    [InlineData(AuthStorage.File, null, "file")]
    [InlineData(AuthStorage.Keyring, "key-from-env", "env")]
    public async Task Status_Should_ShowProfileUrlSourceAndUser(AuthStorage storage, string? environmentKey, string expectedSource)
    {
        AddStoredProfile(storage);
        using var _ = new EnvironmentVariableScope("REDMINE_API_KEY", environmentKey);

        var (result, output) = await RunAsync(() => _authCommand.StatusAsync());

        result.Should().Be(0);
        output.Should().Contain("default").And.Contain(Url).And.MatchRegex($@"Auth source:\s+{expectedSource}\b")
            .And.Contain("Connection successful").And.Contain("Jane Doe")
            .And.NotContain(ApiKey).And.NotContain("key-from-env");
    }

    [Fact]
    public async Task Status_Should_Fail_When_ConnectionFails()
    {
        AddStoredProfile(AuthStorage.Keyring);
        _redmineService.GetCurrentUserAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new RedmineApiException(401, "Unauthorized"));

        var (result, output) = await RunAsync(() => _authCommand.StatusAsync());

        result.Should().Be(1);
        output.Should().Contain("Connection failed");
    }

    [Fact]
    public async Task Status_Should_Fail_When_NotConfiguredOrKeyIsMissing()
    {
        (await RunAsync(() => _authCommand.StatusAsync())).Result.Should().Be(1);

        _config.Profiles["default"] = new Profile { Name = "default", Url = Url };
        var (result, output) = await RunAsync(() => _authCommand.StatusAsync());

        result.Should().Be(1);
        output.Should().Contain("No API key found for profile 'default'");
        await _redmineService.DidNotReceive().GetCurrentUserAsync(Arg.Any<CancellationToken>());
    }

    #endregion

    #region Logout

    [Theory]
    [InlineData(AuthStorage.Keyring)]
    [InlineData(AuthStorage.File)]
    public async Task Logout_Should_RemoveStoredKeyAndBeRepeatable(AuthStorage storage)
    {
        AddStoredProfile(storage);

        (await RunAsync(() => _authCommand.LogoutAsync())).Result.Should().Be(0);
        _keyring.Keys.Should().BeEmpty();
        _file.Keys.Should().BeEmpty();

        var (result, output) = await RunAsync(() => _authCommand.LogoutAsync());
        result.Should().Be(0);
        output.Should().Contain("No stored API key");
    }

    [Fact]
    public async Task Logout_Should_RemoveOnlyTheSpecifiedProfile()
    {
        AddStoredProfile(AuthStorage.Keyring);
        _config.Profiles["other"] = new Profile { Name = "other", Url = Url };
        _keyring.Keys[Url + "|other"] = "other-key";

        (await RunAsync(() => _authCommand.LogoutAsync("other"))).Result.Should().Be(0);

        _keyring.Keys.Should().ContainKey(Account).And.HaveCount(1);
        (await RunAsync(() => _authCommand.LogoutAsync("missing"))).Result.Should().Be(1);
    }

    #endregion

    [Fact]
    public void Create_Should_ExposeOnlyTheAgreedOptions()
    {
        var command = AuthCommand.Create(
            _configService, _redmineService, Substitute.For<ICredentialService>(), Substitute.For<ILogger<AuthCommand>>());

        command.Subcommands.Select(c => c.Name).Should().BeEquivalentTo("login", "status", "logout");
        command.Subcommands.Single(c => c.Name == "login").Options.Where(o => !o.Hidden).Select(o => o.Name)
            .Should().BeEquivalentTo("--url", "--profile", "--with-token", "--insecure-storage");
        command.Subcommands.Single(c => c.Name == "logout").Options.Select(o => o.Name).Should().BeEquivalentTo("--profile");
    }

    private void AddStoredProfile(AuthStorage storage)
    {
        _config.Profiles["default"] = new Profile { Name = "default", Url = Url, AuthStorage = storage };
        (storage == AuthStorage.File ? _file : _keyring).Keys[Account] = ApiKey;
    }

    private Task<(int Result, string Output)> LoginWithTokenAsync(string input, AuthLoginOptions options)
    {
        Console.SetIn(new StringReader(input));
        return RunAsync(() => _authCommand.LoginAsync(options));
    }

    private Task<(int Result, string Output)> RunAsync(Func<Task<int>> action) =>
        _consoleFixture.ExecuteWithTestConsoleAsync(async console =>
        {
            console.Profile.Width = 500;
            return (await action(), console.Output);
        });
}
