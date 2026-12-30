using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using RedmineCLI.ApiClient;
using RedmineCLI.Models;

namespace RedmineCLI.Formatters;

/// <summary>
/// JSON を標準出力へ書く。AnsiConsole は幅で折り返して JSON を壊すため使わない。
/// </summary>
public class JsonFormatter : IJsonFormatter
{
    // 出力は HTML に埋め込まないため、日本語や記号を \uXXXX にしない
    private static readonly RedmineJsonContext _json = new(new JsonSerializerOptions(RedmineJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    public void FormatIssues(List<Issue> issues) => Write(issues, _json.ListIssue);

    // showImages parameter is ignored for JSON output
    public void FormatIssueDetails(Issue issue, bool showImages = false) => Write(issue, _json.Issue);

    public void FormatAttachments(List<Attachment> attachments) => Write(attachments, _json.ListAttachment);

    public void FormatAttachmentDetails(Attachment attachment) => Write(attachment, _json.Attachment);

    public void FormatCloseResult(IssueCloseResult result) => Write(result, _json.IssueCloseResult);

    // For JSON output, we always serialize the full user object
    public void FormatUsers(List<User> users, bool showAllDetails = false) => Write(users, _json.ListUser);

    public void FormatProjects(List<Project> projects) => Write(projects, _json.ListProject);

    public void FormatIssueStatuses(List<IssueStatus> statuses) => Write(statuses, _json.ListIssueStatus);

    public void FormatPriorities(List<Priority> priorities) => Write(priorities, _json.ListPriority);

    public void FormatVersions(List<TargetVersion> versions) => Write(versions, _json.ListTargetVersion);

    private static void Write<T>(T value, JsonTypeInfo<T> typeInfo) => Console.Out.WriteLine(JsonSerializer.Serialize(value, typeInfo));
}
