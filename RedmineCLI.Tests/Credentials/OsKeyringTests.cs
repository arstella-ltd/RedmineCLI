using System.Runtime.Versioning;

using FluentAssertions;

using RedmineCLI.Credentials;
using RedmineCLI.Tests.TestInfrastructure;

namespace RedmineCLI.Tests.Credentials;

public sealed class OsKeyringTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("redmine-keyring-").FullName;
    private readonly ApiKeyId _id = new("https://example.invalid/redmine", $"test \"{Guid.NewGuid():N}\"");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void WindowsKeyring_Should_RoundTrip()
    {
        var keyring = new WindowsKeyring();
        try
        {
            AssertRoundTrip(keyring);
        }
        finally
        {
            keyring.Delete(_id);
        }
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LinuxKeyring_Should_RoundTripWithoutSecretInArguments()
    {
        // 他の版と同じ項目を参照できるよう、属性名も確かめる
        AssertRoundTrip(new LinuxKeyring(WriteFakeCommand("""
            case "$*" in *"service redmine-cli username "*) ;; *) echo "unexpected attributes: $*" >&2; exit 1 ;; esac
            case "$1" in
              store) cat > "$dir/secret" ;;
              lookup) [ -f "$dir/secret" ] && cat "$dir/secret" ;;
              clear) rm "$dir/secret" ;;
            esac
            """)));
        AssertArgumentsDoNotContainSecret();
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void LinuxKeyring_Should_Throw_When_ServiceIsUnavailable()
    {
        var keyring = new LinuxKeyring(WriteFakeCommand("echo 'Cannot autolaunch D-Bus' >&2; exit 1"));

        keyring.Invoking(k => k.Get(_id)).Should().Throw<ApiKeyStoreException>().WithMessage("*Cannot autolaunch D-Bus*");
        keyring.Invoking(k => k.Set(_id, "key")).Should().Throw<ApiKeyStoreException>();
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void MacOsKeyring_Should_RoundTripWithoutSecretInArguments()
    {
        AssertRoundTrip(new MacOsKeyring(WriteFakeCommand("""
            case "$1" in
              -i) sed 's/.* -w "\(.*\)"$/\1/' > "$dir/secret" ;;
              find-generic-password) [ -f "$dir/secret" ] || exit 44; cat "$dir/secret" ;;
              delete-generic-password) [ -f "$dir/secret" ] || exit 44; rm "$dir/secret" ;;
            esac
            """)));
        AssertArgumentsDoNotContainSecret();
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void MacOsKeyring_Should_Throw_When_WriteWasIgnored()
    {
        var keyring = new MacOsKeyring(WriteFakeCommand("[ \"$1\" = -i ] && exit 0; exit 44"));

        keyring.Invoking(k => k.Set(_id, "key")).Should().Throw<ApiKeyStoreException>();
    }

    [Fact]
    public void MissingCommand_Should_ThrowWithInstallHint()
    {
        new LinuxKeyring(Path.Combine(_directory, "missing")).Invoking(k => k.Get(_id))
            .Should().Throw<ApiKeyStoreException>().WithMessage("*Install libsecret-tools*");
    }

    private void AssertRoundTrip(IApiKeyStore keyring)
    {
        keyring.Get(_id).Should().BeNull();
        keyring.Delete(_id).Should().BeFalse();

        keyring.Set(_id, "first-secret");
        keyring.Set(_id, "second-secret");
        keyring.Get(_id).Should().Be("second-secret");

        keyring.Delete(_id).Should().BeTrue();
        keyring.Get(_id).Should().BeNull();
    }

    private void AssertArgumentsDoNotContainSecret() =>
        File.ReadAllText(Path.Combine(_directory, "arguments")).Should().Contain(_id.Account).And.NotContain("-secret");

    [UnsupportedOSPlatform("windows")]
    private string WriteFakeCommand(string body)
    {
        var path = Path.Combine(_directory, "fake");
        File.WriteAllText(path, $"#!/bin/sh\ndir='{_directory}'\nprintf '%s\\n' \"$@\" >> \"$dir/arguments\"\n{body.ReplaceLineEndings("\n")}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
