using System.IO.Compression;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using RedmineCLI.Tests.TestInfrastructure;

using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace RedmineCLI.Tests.Integration;

/// <summary>
/// 実際のプロセスと HTTP サーバーを使い、送るリクエストと標準出力が Go、Rust、Blood 版とそろうことを確かめる
/// </summary>
public sealed class InteropTests : IDisposable
{
    private readonly WireMockServer _redmine = WireMockServer.Start();
    private readonly RedmineProcess _process = new();

    public InteropTests()
    {
        _process.Environment["REDMINE_URL"] = _redmine.Url;
        _process.Environment["REDMINE_API_KEY"] = "key";
    }

    public void Dispose()
    {
        _process.Dispose();
        _redmine.Dispose();
    }

    [Fact]
    public async Task IssueList_Should_PrintOneUtf8LinePerIssue_When_OutputIsRedirected()
    {
        var subject = string.Concat(Enumerable.Repeat("長い件名", 60));
        Respond("/issues.json", JsonSerializer.Serialize(new
        {
            issues = Enumerable.Range(1, 100).Select(id => new { id, subject = $"{subject}{id}", status = new { id = 1, name = "進行中\u001b[2J\nx" } })
        }));

        var result = await _process.RunAsync(["issue", "list", "--limit", "100"]);

        result.Error.Should().BeEmpty();
        result.Output.Should().NotStartWith("\uFEFF").And.NotContain("\u001b");
        var lines = result.Output.TrimEnd().Split('\n');
        lines.Should().HaveCount(104, "100 件に、罫線 3 行と見出し 1 行が付く");
        lines.Count(line => line.Contains(subject) && line.Contains("進行中[2J x")).Should().Be(100);
    }

    [Fact]
    public async Task IssueList_Should_AcceptGzipAndNotRequestUnusedAssociations()
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress))
            gzip.Write("""{"issues":[{"id":1,"subject":"圧縮"}]}"""u8);
        _redmine.Given(Request.Create().WithPath("/issues.json").WithHeader("Accept-Encoding", "*gzip*"))
            .RespondWith(Response.Create().WithHeader("Content-Encoding", "gzip").WithBody(compressed.ToArray()));

        var result = await _process.RunAsync(["issue", "list"]);

        result.Output.Should().Contain("圧縮");
        _redmine.LogEntries.Single().RequestMessage!.Query.Should().NotContainKey("include");
    }

    [Fact]
    public async Task IssueViewJson_Should_KeepServerValues()
    {
        Respond("/issues/1.json", """
            {"issue":{"id":1,"subject":"日本語 <b> & 'x'","author":{"id":2,"name":"山田"},
            "start_date":"2024-01-02","due_date":"2024-12-31","closed_on":"2024-02-03T04:05:06Z","estimated_hours":2.5,"is_private":false,
            "custom_fields":[{"id":1,"name":"区分","value":["甲","\u4e59"]},{"id":2,"name":"n","value":null}],
            "created_on":"2024-01-01T00:00:00Z","updated_on":"2024-01-01T00:00:00Z"}}
            """);

        var result = await _process.RunAsync(["issue", "view", "1", "--json"]);

        result.Output.Should().Contain("日本語 <b> & 'x'").And.Contain("区分").And.Contain("甲").And.NotContain("\\u");
        var issue = JsonDocument.Parse(result.Output).RootElement;
        issue.GetProperty("author").EnumerateObject().Select(property => property.Name).Should().Equal("id", "name");
        issue.GetProperty("start_date").GetString().Should().Be("2024-01-02");
        issue.GetProperty("due_date").GetString().Should().Be("2024-12-31");
        issue.GetProperty("closed_on").GetString().Should().Be("2024-02-03T04:05:06Z");
        issue.GetProperty("estimated_hours").GetRawText().Should().Be("2.5");
        issue.GetProperty("is_private").GetBoolean().Should().BeFalse();
        var values = issue.GetProperty("custom_fields").EnumerateArray().Select(field => field.GetProperty("value")).ToArray();
        values[0].EnumerateArray().Select(value => value.GetString()).Should().Equal("甲", "乙");
        values[1].ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ProjectList_Should_ReturnAllPages()
    {
        foreach (var (offset, count) in new[] { (0, 100), (100, 30) })
        {
            _redmine.Given(Request.Create().WithPath("/projects.json").WithParam("limit", "100").WithParam("offset", $"{offset}"))
                .RespondWith(Response.Create().WithBody(JsonSerializer.Serialize(new
                {
                    projects = Enumerable.Range(offset + 1, count).Select(id => new { id, name = $"P{id}", identifier = $"p{id}" }),
                    total_count = 130
                })));
        }

        var result = await _process.RunAsync(["project", "list", "--json"]);

        JsonDocument.Parse(result.Output).RootElement.EnumerateArray().Select(project => project.GetProperty("id").GetInt32())
            .Should().Equal(Enumerable.Range(1, 130));
        _redmine.LogEntries.Should().HaveCount(2);
    }

    [Fact]
    public async Task IssueClose_Should_SendStatusProgressAndCommentInOnePut()
    {
        Respond("/issue_statuses.json", """{"issue_statuses":[{"id":5,"name":"Closed","is_closed":true}]}""");
        Respond("/issues/1.json", """{"issue":{"id":1,"subject":"S","status":{"id":1,"name":"New"}}}""");

        var result = await _process.RunAsync(["issue", "close", "1", "-m", "完了"]);

        result.ExitCode.Should().Be(0);
        var body = _redmine.LogEntries.Single(entry => entry.RequestMessage!.Method == "PUT").RequestMessage!.Body!;
        var issue = JsonDocument.Parse(body).RootElement.GetProperty("issue");
        issue.EnumerateObject().Select(property => $"{property.Name}={property.Value}")
            .Should().BeEquivalentTo("status_id=5", "done_ratio=100", "notes=完了");
    }

    [Fact]
    public async Task IssueList_Should_FilterByVersionId_When_ProjectIsNotSpecified()
    {
        Respond("/issues.json", """{"issues":[]}""");

        var result = await _process.RunAsync(["issue", "list", "--version", "964"]);

        result.ExitCode.Should().Be(0);
        _redmine.LogEntries.Single().RequestMessage!.Query!["fixed_version_id"].Should().Equal("964");
    }

    [Theory]
    [InlineData("issue", "attachment", "download", "1", "--all")]
    [InlineData("attachment", "download", "3")]
    public async Task Download_Should_StayInOutputDirectory_When_FilenameIsHostile(params string[] arguments)
    {
        const string attachment = """{"id":3,"filename":"../../[red]evil\u001b[2J.txt","filesize":4}""";
        Respond("/issues/1.json", $$$"""{"issue":{"id":1,"subject":"S","attachments":[{{{attachment}}}]}}""");
        Respond("/attachments/3.json", $$$"""{"attachment":{{{attachment}}}}""");
        Respond("/attachments/download/3", "body");
        var output = Directory.CreateDirectory(Path.Combine(_process.ConfigDirectory, "a", "b")).FullName;

        var result = await _process.RunAsync([.. arguments, "--output", output]);

        result.ExitCode.Should().Be(0, result.Error);
        result.Output.Should().Contain("[red]evil[2J.txt").And.NotContain("\u001b[2J");
        Directory.GetFiles(_process.ConfigDirectory, "*", SearchOption.AllDirectories)
            .Should().Equal(Path.Combine(output, "[red]evil[2J.txt"));
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("calc.exe")]
    public async Task Web_Should_RejectUrlOtherThanHttp(string url)
    {
        _process.Environment["REDMINE_URL"] = null;
        _process.Environment["REDMINE_CLI_DISABLE_BROWSER"] = "1";
        File.WriteAllText(_process.ConfigFile, $"current_profile: default\nprofiles:\n  default:\n    url: {url}\n");

        var result = await _process.RunAsync(["issue", "view", "1", "--web"]);

        result.ExitCode.Should().Be(1);
        result.Error.Should().Contain("Only HTTP and HTTPS URLs");
    }

    [Fact]
    public async Task Version_Should_BePrintedAlone()
    {
        var result = await _process.RunAsync(["--version"]);

        result.ExitCode.Should().Be(0);
        result.Output.Should().MatchRegex(@"^\d+\.\d+\.\d+(\+[0-9a-f]+)?\r?\n$");
    }

    private void Respond(string path, string body) =>
        _redmine.Given(Request.Create().WithPath(path)).RespondWith(Response.Create().WithBody(body, encoding: Encoding.UTF8));
}
