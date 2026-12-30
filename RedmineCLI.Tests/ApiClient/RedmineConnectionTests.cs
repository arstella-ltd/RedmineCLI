using System.Net;

using FluentAssertions;

using RedmineCLI.ApiClient;
using RedmineCLI.Exceptions;

namespace RedmineCLI.Tests.ApiClient;

public sealed class RedmineConnectionTests
{
    private const string ApiKey = "connection-test-key";

    [Theory]
    [InlineData("https://example.com/redmine", "issues.json", true)]
    [InlineData("https://example.com/redmine", "https://EXAMPLE.com:443/other", true)]
    [InlineData("https://example.com", "http://example.com/a", false)]
    [InlineData("https://example.com", "https://example.com:8443/a", false)]
    [InlineData("https://example.com", "https://sub.example.com/a", false)]
    [InlineData("https://example.com", "https://example.com.evil.test/a", false)]
    [InlineData("https://example.com", "https://example.com@evil.test/a", false)]
    [InlineData("http://example.com:3000", "http://example.com:3000/a", true)]
    [InlineData("http://example.com:3000", "http://example.com/a", false)]
    public async Task Send_Should_AttachKeyOnlyToConfiguredOrigin(string baseUrl, string url, bool expected)
    {
        var handler = new RecordingHandler();

        await SendAsync(handler, baseUrl, url, RedirectPolicy.AnyOrigin);

        handler.Requests.Should().ContainSingle().Which.HasKey.Should().Be(expected);
    }

    [Theory]
    [InlineData("https://example.com", "http://example.com/a")]
    [InlineData("https://example.com", "file:///etc/passwd")]
    public async Task Send_Should_NotFollowRedirectToInsecureScheme(string baseUrl, string location)
    {
        var handler = new RecordingHandler(location);

        await FluentActions.Awaiting(() => SendAsync(handler, baseUrl, "a", RedirectPolicy.AnyOrigin))
            .Should().ThrowAsync<RedmineApiException>();

        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Send_Should_StopRedirectLoop()
    {
        var handler = new RecordingHandler("/loop");

        await FluentActions.Awaiting(() => SendAsync(handler, "https://example.com", "loop", RedirectPolicy.SameOrigin))
            .Should().ThrowAsync<RedmineApiException>();

        handler.Requests.Should().HaveCount(11);
    }

    private static async Task SendAsync(HttpMessageHandler handler, string baseUrl, string url, RedirectPolicy policy)
    {
        using var client = new HttpClient(handler);
        using var _ = await new RedmineConnection(client, baseUrl, ApiKey).SendAsync(HttpMethod.Get, url, null, policy, default);
    }

    private sealed class RecordingHandler(string? location = null) : HttpMessageHandler
    {
        public List<(Uri Url, bool HasKey)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Headers.Contains("X-Redmine-API-Key")));

            var response = new HttpResponseMessage(location == null ? HttpStatusCode.OK : HttpStatusCode.Found);
            if (location != null)
                response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            return Task.FromResult(response);
        }
    }
}
