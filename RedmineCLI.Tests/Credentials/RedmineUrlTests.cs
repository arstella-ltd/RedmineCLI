using FluentAssertions;

using RedmineCLI.Credentials;

namespace RedmineCLI.Tests.Credentials;

public class RedmineUrlTests
{
    [Theory]
    [InlineData("HTTPS://Example.COM/", "https://example.com")]
    [InlineData("https://example.com:443/Redmine/", "https://example.com/Redmine")]
    [InlineData(" http://example.com:3000/redmine?x=1#top ", "http://example.com:3000/redmine")]
    public void TryNormalize_Should_ReturnCanonicalUrl(string input, string expected)
    {
        RedmineUrl.TryNormalize(input, out var normalized, out _).Should().BeTrue();
        normalized.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-url")]
    [InlineData("ftp://example.com")]
    [InlineData("https://user:secret@example.com")]
    public void TryNormalize_Should_RejectInvalidUrl(string input)
    {
        RedmineUrl.TryNormalize(input, out _, out var error).Should().BeFalse();
        error.Should().NotBeEmpty().And.NotContain("secret");
    }
}
