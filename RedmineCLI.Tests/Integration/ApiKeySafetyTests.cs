using FluentAssertions;

using RedmineCLI.Tests.TestInfrastructure;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace RedmineCLI.Tests.Integration;

/// <summary>
/// 実際のプロセスと HTTP サーバーを使い、API キーが接続先以外と出力に漏れないことを確かめる
/// </summary>
public sealed class ApiKeySafetyTests : IDisposable
{
    private const string ApiKey = "0123456789abcdef-Secret/Key";
    private const string UserJson = """{"user":{"id":1,"login":"jdoe"}}""";
    private const string IssueJson = """{"issue":{"id":1,"subject":"Server subject"}}""";
    private const string IssuesJson = """{"issues":[{"id":1,"subject":"Server subject"}],"total_count":1}""";

    private readonly WireMockServer _redmine = WireMockServer.Start();
    private readonly WireMockServer _other = WireMockServer.Start();
    private readonly RedmineProcess _process = new();

    public ApiKeySafetyTests()
    {
        _process.Environment["REDMINE_URL"] = _redmine.Url;
        _process.Environment["REDMINE_API_KEY"] = ApiKey;
        _other.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(200).WithBody("from other"));
    }

    public void Dispose()
    {
        _process.Dispose();
        _redmine.Dispose();
        _other.Dispose();
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task ApiGet_Should_NotFollowRedirectToOtherOrigin(int status)
    {
        Redirect("/issues.json", status, $"{_other.Url}/issues.json");

        var result = await _process.RunAsync(["issue", "list"]);

        result.ExitCode.Should().Be(1);
        result.Error.Should().Contain("The server redirected the request");
        _other.LogEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task ApiGet_Should_FollowRedirectWithKey_When_OriginIsSame()
    {
        Redirect("/issues.json", 302, "/moved.json");
        Respond("/moved.json", 200, IssuesJson);

        var result = await _process.RunAsync(["issue", "list"]);

        result.ExitCode.Should().Be(0);
        KeysSentTo(_redmine).Should().Equal(ApiKey, ApiKey);
    }

    [Theory]
    [InlineData(302, "comment", "1", "-m", "note")]
    [InlineData(307, "comment", "1", "-m", "note")]
    [InlineData(307, "edit", "1", "--assignee", "")]
    [InlineData(308, "create", "--project", "1", "--title", "New")]
    public async Task Update_Should_NotFollowRedirect(int status, params string[] arguments)
    {
        Respond("/issues/1.json", 200, IssueJson);
        foreach (var path in new[] { "/issues/1.json", "/issues.json" })
        {
            _redmine.Given(Request.Create().WithPath(path).UsingMethod("PUT", "POST")).AtPriority(-1)
                .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Location", $"{_other.Url}{path}"));
        }

        var result = await _process.RunAsync(["issue", .. arguments]);

        result.ExitCode.Should().Be(1);
        result.Error.Should().Contain("The server redirected the request");
        _other.LogEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task Login_Should_RejectRedirectAndSaveNothing()
    {
        Redirect("/users/current.json", 302, $"{_other.Url}/users/current.json");

        var result = await LoginAsync(ApiKey);

        result.ExitCode.Should().Be(1);
        result.Error.Should().Contain("The server redirected the request");
        _other.LogEntries.Should().BeEmpty();
        Directory.GetFiles(_process.ConfigDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task Download_Should_FollowRedirectToOtherOriginWithoutKey()
    {
        Respond("/attachments/3.json", 200, """{"attachment":{"id":3,"filename":"a.txt","filesize":10}}""");
        Redirect("/attachments/download/3", 302, $"{_other.Url}/storage/a.txt");

        var result = await _process.RunAsync(["attachment", "download", "3", "--output", _process.ConfigDirectory]);

        result.ExitCode.Should().Be(0);
        File.ReadAllText(Path.Combine(_process.ConfigDirectory, "a.txt")).Should().Be("from other");
        KeysSentTo(_other).Should().Equal([null]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Image_Should_ReceiveKeyOnlyFromConfiguredOrigin(bool sameOrigin)
    {
        var imageServer = sameOrigin ? _redmine : _other;
        Respond("/attachments/3.json", 200,
            $$$"""{"attachment":{"id":3,"filename":"a.png","content_type":"image/png","content_url":"{{{imageServer.Url}}}/image/a.png"}}""");

        await _process.RunAsync(["attachment", "view", "3", "--image"]);

        var request = imageServer.LogEntries.Single(entry => entry.RequestMessage!.Path == "/image/a.png");
        KeyOf(request.RequestMessage!.Headers!).Should().Be(sameOrigin ? ApiKey : null);
    }

    [Theory]
    [InlineData(422, """{"errors":["Invalid key KEY"]}""")]
    [InlineData(500, "Internal error for KEY")]
    [InlineData(400, "Bad request ?key=ESCAPED")]
    public async Task ErrorOutput_Should_NotContainKeyEchoedByServer(int status, string body)
    {
        body = body.Replace("KEY", ApiKey).Replace("ESCAPED", Uri.EscapeDataString(ApiKey));
        _redmine.Given(Request.Create()).RespondWith(Response.Create().WithStatusCode(status).WithBody(body));

        string[][] commands =
        [
            ["issue", "list"], ["issue", "view", "1"], ["issue", "comment", "1", "-m", "note"],
            ["issue", "close", "1", "--status", "5", "--json"], ["attachment", "download", "3"], ["user", "list"], ["auth", "status"]
        ];
        var results = await Task.WhenAll(
            commands.Select(command => _process.RunAsync([.. command, "--verbose"])).Append(LoginAsync(ApiKey, "--verbose")));

        results.Should().AllSatisfy(result =>
        {
            result.ExitCode.Should().Be(1);
            (result.Output + result.Error).Should().Contain("[REDACTED]");
            ShouldNotContainKey(result);
        });
    }

    [Fact]
    public async Task ErrorOutput_Should_NotContainKey_When_RedirectUrlContainsIt()
    {
        Redirect("/issues.json", 302, $"{_other.Url}/?key={Uri.EscapeDataString(ApiKey)}");

        var result = await _process.RunAsync(["issue", "list", "--verbose"]);

        result.Error.Should().Contain("[REDACTED]");
        ShouldNotContainKey(result);
    }

    [Fact]
    public async Task ErrorOutput_Should_NotContainKey_When_ResponseCannotBeParsed()
    {
        Respond("/issues.json", 200, $$"""{"issues":[{"id":1,"created_on":"{{ApiKey}}"}]}""");

        var result = await _process.RunAsync(["issue", "list", "--verbose"]);

        result.ExitCode.Should().Be(1);
        ShouldNotContainKey(result);
    }

    [Fact]
    public async Task EnvironmentKey_Should_BeSentOnlyToEnvironmentUrl()
    {
        File.WriteAllText(_process.ConfigFile, $"current_profile: default\nprofiles:\n  default:\n    url: {_other.Url}\n");
        Respond("/issues.json", 200, IssuesJson);

        var result = await _process.RunAsync(["issue", "list"]);

        result.ExitCode.Should().Be(0);
        KeysSentTo(_redmine).Should().Equal(ApiKey);
        _other.LogEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task FailedLogin_Should_KeepPreviousProfileUsableWithPreviousKey()
    {
        _process.Environment["REDMINE_URL"] = null;
        _process.Environment["REDMINE_API_KEY"] = null;
        Respond("/users/current.json", 200, UserJson);
        Respond("/issues.json", 200, IssuesJson);
        _other.Given(Request.Create().WithPath("/users/current.json")).AtPriority(-1).RespondWith(Response.Create().WithBody(UserJson));
        (await LoginAsync("old-key")).ExitCode.Should().Be(0);

        // config.yml を書き込めなくして、キーの保存後に失敗させる
        File.SetAttributes(_process.ConfigFile, FileAttributes.ReadOnly);
        var failed = await _process.RunAsync(["auth", "login", "--url", _other.Url!, "--with-token", "--insecure-storage"], "new-key");
        failed.ExitCode.Should().Be(1);
        KeysSentTo(_other).Should().Equal("new-key");

        (await _process.RunAsync(["issue", "list"])).ExitCode.Should().Be(0);
        KeysSentTo(_redmine).Should().Equal("old-key", "old-key");
        File.ReadAllText(Path.Combine(_process.ConfigDirectory, "credentials.yml")).Should().NotContain("new-key");
    }

    [Fact]
    public async Task IssueList_Should_ApplyConfiguredPageSizeAndOutputFormat()
    {
        Respond("/issues.json", 200, IssuesJson);
        (await _process.RunAsync(["config", "set", "page_size", "7"])).ExitCode.Should().Be(0);
        (await _process.RunAsync(["config", "set", "output_format", "json"])).ExitCode.Should().Be(0);

        var configured = await _process.RunAsync(["issue", "list"]);
        var overridden = await _process.RunAsync(["issue", "list", "--json=false", "--limit", "3"]);

        configured.Output.Should().StartWith("[").And.Contain("\"subject\": \"Server subject\"");
        overridden.Output.Should().Contain("│ ID │").And.NotContain("\"subject\"");
        _redmine.LogEntries.Select(entry => entry.RequestMessage!.Query!["limit"].Single()).Should().Equal("7", "3");
    }

    [Theory]
    [InlineData("--done-ratio", "50")]
    [InlineData("--assignee", "")]
    public async Task IssueEdit_Should_NotSendSubject_When_NotSpecified(params string[] options)
    {
        Respond("/issues/1.json", 200, IssueJson);

        var result = await _process.RunAsync(["issue", "edit", "1", .. options]);

        result.ExitCode.Should().Be(0);
        _redmine.LogEntries.Single(entry => entry.RequestMessage!.Method == "PUT").RequestMessage!.Body.Should().NotContain("subject");
    }

    private Task<RedmineProcess.Result> LoginAsync(string apiKey, params string[] options) =>
        _process.RunAsync(["auth", "login", "--url", _redmine.Url!, "--with-token", "--insecure-storage", .. options], apiKey);

    private void Respond(string path, int status, string body) =>
        _redmine.Given(Request.Create().WithPath(path)).RespondWith(Response.Create().WithStatusCode(status).WithBody(body));

    private void Redirect(string path, int status, string location) =>
        _redmine.Given(Request.Create().WithPath(path))
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("Location", location));

    private static void ShouldNotContainKey(RedmineProcess.Result result)
    {
        foreach (var key in new[] { ApiKey, Uri.EscapeDataString(ApiKey) })
        {
            result.Output.Should().NotContainEquivalentOf(key);
            result.Error.Should().NotContainEquivalentOf(key);
        }
    }

    private static IEnumerable<string?> KeysSentTo(WireMockServer server) =>
        server.LogEntries.Select(entry => KeyOf(entry.RequestMessage!.Headers!));

    private static string? KeyOf(IDictionary<string, WireMock.Types.WireMockList<string>> headers) =>
        headers.FirstOrDefault(header => header.Key.Equals("X-Redmine-API-Key", StringComparison.OrdinalIgnoreCase)).Value?.Single();
}
