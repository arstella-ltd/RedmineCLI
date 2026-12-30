using FluentAssertions;

using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Models;
using RedmineCLI.Tests.TestInfrastructure;

namespace RedmineCLI.Tests.Credentials;

public sealed class CredentialServiceTests : IDisposable
{
    private readonly InMemoryApiKeyStore _keyring = new();
    private readonly InMemoryApiKeyStore _file = new();
    private readonly EnvironmentVariableScope _environment = new("REDMINE_API_KEY", null);
    private readonly CredentialService _service;

    public CredentialServiceTests()
    {
        _service = new CredentialService(_keyring, _file);
    }

    public void Dispose() => _environment.Dispose();

    [Fact]
    public void Store_Should_UseKeyringAccountOfNormalizedUrlAndProfile()
    {
        _service.Store(new Profile { Name = "work", Url = "https://Example.com/redmine/" }, "key");

        _keyring.Keys.Should().Equal(new Dictionary<string, string> { ["https://example.com/redmine|work"] = "key" });
        _file.Keys.Should().BeEmpty();
    }

    [Theory]
    [InlineData(AuthStorage.Keyring, ApiKeySource.Keyring)]
    [InlineData(AuthStorage.File, ApiKeySource.File)]
    public void Resolve_Should_ReadOnlyTheStorageOfTheProfile(AuthStorage storage, ApiKeySource expected)
    {
        var profile = new Profile { Name = "work", Url = "https://example.com", AuthStorage = storage };
        _service.Store(profile, "key");

        _service.Resolve(profile).Should().BeEquivalentTo(new ResolvedApiKey("key", expected));

        profile.AuthStorage = storage == AuthStorage.File ? AuthStorage.Keyring : AuthStorage.File;
        _service.Resolve(profile).Should().BeNull();
    }

    [Fact]
    public void Resolve_Should_PreferEnvironmentVariableWithoutTouchingStorage()
    {
        _keyring.Failure = new ApiKeyStoreException("locked");
        using var _ = new EnvironmentVariableScope("REDMINE_API_KEY", "from-env");

        _service.Resolve(new Profile { Name = "work", Url = "https://example.com" })
            .Should().BeEquivalentTo(new ResolvedApiKey("from-env", ApiKeySource.Env));
        _file.Keys.Should().BeEmpty();
    }

    [Fact]
    public void KeyringFailure_Should_NotFallBackToFile()
    {
        var profile = new Profile { Name = "work", Url = "https://example.com" };
        _file.Keys["https://example.com|work"] = "plain";
        _keyring.Failure = new ApiKeyStoreException("locked");

        _service.Invoking(s => s.Resolve(profile)).Should().Throw<ApiKeyStoreException>();
        _service.Invoking(s => s.Store(profile, "new")).Should().Throw<ApiKeyStoreException>();
        _file.Keys.Values.Should().Equal("plain");
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("line\nbreak")]
    [InlineData("鍵")]
    public void Store_Should_RejectKeysThatCannotBeSentAsHeader(string apiKey)
    {
        _service.Invoking(s => s.Store(new Profile { Name = "work", Url = "https://example.com" }, apiKey))
            .Should().Throw<ValidationException>().WithMessage("API key is empty or contains invalid characters.");
    }

    [Fact]
    public void ResolvedApiKey_Should_NotExposeValueInToString()
    {
        new ResolvedApiKey("secret", ApiKeySource.Env).ToString().Should().NotContain("secret");
    }
}
