using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using FluentAssertions;

using RedmineCLI.Credentials;
using RedmineCLI.Tests.TestInfrastructure;

namespace RedmineCLI.Tests.Credentials;

public sealed class CredentialsFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"redmine-test-{Guid.NewGuid():N}");
    private readonly string _path;
    private readonly CredentialsFile _store;
    private readonly ApiKeyId _work = new("https://example.com", "work");
    private readonly ApiKeyId _home = new("https://example.org", "home");

    public CredentialsFileTests()
    {
        _path = Path.Combine(_directory, "credentials.yml");
        _store = new CredentialsFile(_path);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Set_Should_KeepKeysOfOtherProfiles()
    {
        _store.Set(_work, "key-1");
        _store.Set(_home, "key-2");
        _store.Set(_work, "0123456789");

        _store.Get(_work).Should().Be("0123456789");
        _store.Get(_home).Should().Be("key-2");
        Directory.GetFiles(_directory).Should().Equal(_path);
    }

    [Fact]
    public void Delete_Should_RemoveOnlyTheProfile_AndFileWhenEmpty()
    {
        _store.Set(_work, "key-1");
        _store.Set(_home, "key-2");

        _store.Delete(_work).Should().BeTrue();
        _store.Get(_work).Should().BeNull();
        _store.Get(_home).Should().Be("key-2");
        _store.Delete(_work).Should().BeFalse();

        _store.Delete(_home).Should().BeTrue();
        File.Exists(_path).Should().BeFalse();
    }

    [Fact]
    public void Get_Should_ReturnKeyOnlyForUrlItWasStoredWith()
    {
        _store.Set(_work, "key-1");

        _store.Get(_work with { BaseUrl = "https://old.example.com" }).Should().BeNull();
        _store.Get(_work).Should().Be("key-1");
    }

    [Fact]
    public void Get_Should_IgnoreEntryWithoutUrl()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_path, "profiles:\n  work:\n    api_key: key-1\n");

        _store.Get(_work).Should().BeNull();
    }

    [Fact]
    public void Get_Should_NotExposeContent_When_FileIsCorrupted()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_path, "profiles: [secret-value");

        _store.Invoking(s => s.Get(_work)).Should().Throw<ApiKeyStoreException>()
            .Which.ToString().Should().NotContain("secret-value");
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void Set_Should_AllowOnlyCurrentUser_OnWindows()
    {
        _store.Set(_work, "key-1");
        _store.Set(_work, "key-2");

        var security = new FileInfo(_path).GetAccessControl();
        security.AreAccessRulesProtected.Should().BeTrue();
        security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(rule => rule.IdentityReference).Should().Equal(WindowsIdentity.GetCurrent().User!);
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Set_Should_UseMode0600_OnUnix()
    {
        _store.Set(_work, "key-1");

        File.GetUnixFileMode(_path).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
