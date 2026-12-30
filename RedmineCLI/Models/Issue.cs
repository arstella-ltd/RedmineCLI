using System.Text.Json;
using System.Text.Json.Serialization;

using RedmineCLI.Exceptions;

namespace RedmineCLI.Models;

public class Issue : IEquatable<Issue>
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("project")]
    public Project? Project { get; set; }

    [JsonPropertyName("tracker")]
    public Tracker? Tracker { get; set; }

    [JsonPropertyName("status")]
    public IssueStatus? Status { get; set; }

    [JsonPropertyName("priority")]
    public Priority? Priority { get; set; }

    [JsonPropertyName("assigned_to")]
    public User? AssignedTo { get; set; }

    [JsonPropertyName("author")]
    public User? Author { get; set; }

    [JsonPropertyName("fixed_version")]
    public TargetVersion? FixedVersion { get; set; }

    [JsonPropertyName("created_on")]
    public DateTime CreatedOn { get; set; }

    [JsonPropertyName("updated_on")]
    public DateTime UpdatedOn { get; set; }

    [JsonPropertyName("done_ratio")]
    public int? DoneRatio { get; set; }

    [JsonPropertyName("start_date")]
    public DateOnly? StartDate { get; set; }

    [JsonPropertyName("due_date")]
    public DateOnly? DueDate { get; set; }

    [JsonPropertyName("closed_on")]
    public DateTime? ClosedOn { get; set; }

    [JsonPropertyName("estimated_hours")]
    public decimal? EstimatedHours { get; set; }

    [JsonPropertyName("is_private")]
    public bool? IsPrivate { get; set; }

    // 値の型が項目の種類によって異なるため、受け取った JSON のまま出力する
    [JsonPropertyName("custom_fields")]
    public JsonElement? CustomFields { get; set; }

    [JsonPropertyName("journals")]
    public List<Journal>? Journals { get; set; }

    [JsonPropertyName("attachments")]
    public List<Attachment>? Attachments { get; set; }

    // Used for search results to indicate the type (e.g., "issue", "issue-closed")
    [JsonPropertyName("type")]
    public string? SearchResultType { get; set; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Subject))
        {
            throw new ValidationException("Subject is required");
        }
    }

    public bool Equals(Issue? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Id == other.Id;
    }

    public override bool Equals(object? obj)
    {
        return Equals(obj as Issue);
    }

    public override int GetHashCode()
    {
        return Id.GetHashCode();
    }
}
