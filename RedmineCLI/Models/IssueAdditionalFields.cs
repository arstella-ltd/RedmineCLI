namespace RedmineCLI.Models;

/// <summary>
/// チケットの作成・更新で任意に指定する項目。トラッカー、優先度、対象バージョンは名前と ID のどちらでも指定できる。
/// </summary>
public record IssueAdditionalFields(
    string? Tracker = null,
    string? Priority = null,
    string? Version = null,
    string? Notes = null)
{
    public bool IsEmpty =>
        string.IsNullOrEmpty(Tracker) && string.IsNullOrEmpty(Priority) &&
        string.IsNullOrEmpty(Version) && string.IsNullOrEmpty(Notes);
}
