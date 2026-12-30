using System.Text.Json.Serialization;

namespace RedmineCLI.Models;

/// <summary>
/// issue close --json の出力
/// </summary>
public class IssueCloseResult
{
    [JsonPropertyName("closed")]
    public List<ClosedIssue> Closed { get; set; } = [];

    [JsonPropertyName("errors")]
    public List<CloseError> Errors { get; set; } = [];

    public record ClosedIssue(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("done_ratio")] int? DoneRatio);

    public record CloseError([property: JsonPropertyName("error")] string Error);
}
