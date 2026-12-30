using System.Globalization;

using RedmineCLI.ApiClient;
using RedmineCLI.Models;
using RedmineCLI.Utils;

using Spectre.Console;

namespace RedmineCLI.Formatters;

public class TableFormatter : ITableFormatter
{
    private readonly ITimeHelper _timeHelper;
    private readonly IRedmineApiClient? _apiClient;
    private readonly ImageReferenceDetector _imageDetector;
    private readonly InlineImageRenderer _inlineImageRenderer;
    private TimeFormat _timeFormat = TimeFormat.Relative;

    public TableFormatter(ITimeHelper timeHelper, IRedmineApiClient? apiClient = null)
    {
        _timeHelper = timeHelper;
        _apiClient = apiClient;
        _imageDetector = new ImageReferenceDetector();
        _inlineImageRenderer = new InlineImageRenderer(_apiClient);
    }

    public void SetTimeFormat(TimeFormat format)
    {
        _timeFormat = format;
    }

    public void FormatIssues(List<Issue> issues)
    {
        if (issues.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No issues found.[/]");
            return;
        }

        var table = new Table();

        // Check if any issue has a SearchResultType (indicates search results)
        bool hasSearchResultType = issues.Any(i => !string.IsNullOrEmpty(i.SearchResultType));

        table.AddColumn("ID");
        if (hasSearchResultType)
        {
            table.AddColumn("Type");
        }
        table.AddColumn("Subject");
        table.AddColumn("Priority");
        table.AddColumn("Status");
        table.AddColumn("Assignee");
        table.AddColumn("Project");
        table.AddColumn("Due Date");
        table.AddColumn("Updated");

        foreach (var issue in issues)
        {
            if (hasSearchResultType)
            {
                table.AddRow(
                    issue.Id.ToString(),
                    TerminalText.Escape(issue.SearchResultType ?? "issue"),
                    TerminalText.Escape(issue.Subject ?? string.Empty),
                    TerminalText.Escape(issue.Priority?.Name ?? "Normal"),
                    TerminalText.Escape(issue.Status?.Name ?? "Unknown"),
                    TerminalText.Escape(issue.AssignedTo?.DisplayName ?? "Unassigned"),
                    TerminalText.Escape(issue.Project?.Name ?? "No Project"),
                    FormatDate(issue.DueDate),
                    _timeHelper.FormatTime(issue.UpdatedOn, _timeFormat)
                );
            }
            else
            {
                table.AddRow(
                    issue.Id.ToString(),
                    TerminalText.Escape(issue.Subject ?? string.Empty),
                    TerminalText.Escape(issue.Priority?.Name ?? "Normal"),
                    TerminalText.Escape(issue.Status?.Name ?? "Unknown"),
                    TerminalText.Escape(issue.AssignedTo?.DisplayName ?? "Unassigned"),
                    TerminalText.Escape(issue.Project?.Name ?? "No Project"),
                    FormatDate(issue.DueDate),
                    _timeHelper.FormatTime(issue.UpdatedOn, _timeFormat)
                );
            }
        }

        AnsiConsole.Write(table);
    }

    public void FormatIssueDetails(Issue issue)
    {
        FormatIssueDetails(issue, false);
    }

    public void FormatIssueDetails(Issue issue, bool showImages)
    {
        FormatIssueDetails(issue, showImages, false);
    }

    public void FormatIssueDetails(Issue issue, bool showImages, bool showAllComments)
    {
        // Basic issue details - Display as bold title
        AnsiConsole.MarkupLine($"[bold]#{issue.Id} {TerminalText.Escape(issue.Subject)}[/]");
        AnsiConsole.WriteLine();

        // Issue properties
        var grid = new Grid();
        grid.AddColumn();
        grid.AddColumn();

        grid.AddRow("[bold]Status:[/]", TerminalText.Escape(issue.Status?.Name ?? "Unknown"));
        grid.AddRow("[bold]Priority:[/]", TerminalText.Escape(issue.Priority?.Name ?? "Normal"));
        grid.AddRow("[bold]Assignee:[/]", TerminalText.Escape(issue.AssignedTo?.DisplayName ?? "Unassigned"));
        grid.AddRow("[bold]Project:[/]", TerminalText.Escape(issue.Project?.Name ?? "No Project"));
        grid.AddRow("[bold]Version:[/]", TerminalText.Escape(issue.FixedVersion?.Name ?? "Not set"));
        grid.AddRow("[bold]Progress:[/]", $"{issue.DoneRatio ?? 0}%");
        grid.AddRow("[bold]Due Date:[/]", FormatDate(issue.DueDate));
        grid.AddRow("[bold]Created:[/]", _timeHelper.FormatTime(issue.CreatedOn, _timeFormat));
        grid.AddRow("[bold]Updated:[/]", _timeHelper.FormatTime(issue.UpdatedOn, _timeFormat));

        AnsiConsole.Write(grid);
        AnsiConsole.WriteLine();

        // Description
        if (!string.IsNullOrWhiteSpace(issue.Description))
        {
            AnsiConsole.MarkupLine("[bold]Description:[/]");
            RenderTextWithColoredHeaders(issue.Description, issue.Attachments, showImages, "  ");
            AnsiConsole.WriteLine();
        }

        // History/Journals
        if (issue.Journals != null && issue.Journals.Count > 0)
        {
            AnsiConsole.MarkupLine("[bold]History:[/]");

            // Filter journals to show only comments (journals with notes)
            var journalsWithNotes = issue.Journals
                .Where(j => !string.IsNullOrWhiteSpace(j.Notes))
                .OrderBy(j => j.CreatedOn)
                .ToList();

            // Determine which journals to show
            List<Journal> journalsToShow;
            int hiddenCommentsCount = 0;

            if (showAllComments)
            {
                // Show all journals (including status changes)
                journalsToShow = issue.Journals.OrderBy(j => j.CreatedOn).ToList();
            }
            else
            {
                // Show only the latest comment and all status changes
                var statusChangeJournals = issue.Journals
                    .Where(j => string.IsNullOrWhiteSpace(j.Notes) && j.Details != null && j.Details.Count > 0)
                    .ToList();

                var latestComment = journalsWithNotes.LastOrDefault();

                if (latestComment != null)
                {
                    journalsToShow = statusChangeJournals.Concat(new[] { latestComment })
                        .OrderBy(j => j.CreatedOn)
                        .ToList();
                    hiddenCommentsCount = journalsWithNotes.Count - 1;
                }
                else
                {
                    journalsToShow = statusChangeJournals.OrderBy(j => j.CreatedOn).ToList();
                }
            }

            // Show hidden comments message before the latest comment if we're not showing all comments
            if (!showAllComments && hiddenCommentsCount > 0)
            {
                // Show status changes first
                var statusChanges = journalsToShow.Where(j => string.IsNullOrWhiteSpace(j.Notes) && j.Details != null && j.Details.Count > 0).ToList();
                foreach (var journal in statusChanges)
                {
                    AnsiConsole.WriteLine();
                    AnsiConsole.MarkupLine($"[grey]#{journal.Id} - {TerminalText.Escape(journal.User?.DisplayName ?? "Unknown")} - {_timeHelper.FormatTime(journal.CreatedOn, _timeFormat)}[/]");

                    // Show changes
                    if (journal.Details != null && journal.Details.Count > 0)
                    {
                        foreach (var detail in journal.Details)
                        {
                            if (detail.Property == "attr")
                            {
                                var oldValue = TerminalText.Escape(detail.OldValue ?? "");
                                var newValue = TerminalText.Escape(detail.NewValue ?? "");
                                AnsiConsole.MarkupLine($"  [yellow]Changed {TerminalText.Escape(detail.Name)} from '{oldValue}' to '{newValue}'[/]");
                            }
                        }
                    }
                }

                // Show separator
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"[grey]———————— Not showing {hiddenCommentsCount} comment{(hiddenCommentsCount > 1 ? "s" : "")} ————————[/]");
            }

            // Show all journals or just the latest comment
            var journalsToDisplay = showAllComments ? journalsToShow : journalsToShow.Where(j => !string.IsNullOrWhiteSpace(j.Notes)).ToList();

            foreach (var journal in journalsToDisplay)
            {
                AnsiConsole.WriteLine();

                // Check if this is the newest comment
                bool isNewestComment = !showAllComments && journal == journalsWithNotes.LastOrDefault();

                if (isNewestComment)
                {
                    // Special formatting for newest comment
                    AnsiConsole.MarkupLine($"[grey]#{journal.Id} - {TerminalText.Escape(journal.User?.DisplayName ?? "Unknown")} - {_timeHelper.FormatTime(journal.CreatedOn, _timeFormat)} - [/][yellow]Newest comment[/]");
                }
                else
                {
                    AnsiConsole.MarkupLine($"[grey]#{journal.Id} - {TerminalText.Escape(journal.User?.DisplayName ?? "Unknown")} - {_timeHelper.FormatTime(journal.CreatedOn, _timeFormat)}[/]");
                }

                // Show changes (only when showing all comments)
                if (showAllComments && journal.Details != null && journal.Details.Count > 0)
                {
                    foreach (var detail in journal.Details)
                    {
                        if (detail.Property == "attr")
                        {
                            var oldValue = TerminalText.Escape(detail.OldValue ?? "");
                            var newValue = TerminalText.Escape(detail.NewValue ?? "");
                            AnsiConsole.MarkupLine($"  [yellow]Changed {TerminalText.Escape(detail.Name)} from '{oldValue}' to '{newValue}'[/]");
                        }
                    }
                }

                // Show notes with colored headers
                if (!string.IsNullOrWhiteSpace(journal.Notes))
                {
                    RenderTextWithColoredHeaders(journal.Notes, issue.Attachments, showImages, "  ");
                }
            }

            AnsiConsole.WriteLine();
        }

        // Attachments
        if (issue.Attachments != null && issue.Attachments.Count > 0)
        {
            AnsiConsole.MarkupLine("[bold]Attachments:[/]");

            var attachmentTable = new Table();
            attachmentTable.AddColumn("ID");
            attachmentTable.AddColumn("Filename");
            attachmentTable.AddColumn("Size");
            attachmentTable.AddColumn("Author");
            attachmentTable.AddColumn("Created");

            foreach (var attachment in issue.Attachments)
            {
                attachmentTable.AddRow(
                    $"#{attachment.Id}",
                    TerminalText.Escape(attachment.Filename),
                    FormatFileSize(attachment.Filesize),
                    TerminalText.Escape(attachment.Author?.DisplayName ?? "Unknown"),
                    _timeHelper.FormatTime(attachment.CreatedOn, _timeFormat)
                );
            }

            AnsiConsole.Write(attachmentTable);
        }

        // Show notifications at the end
        bool showedNotification = false;

        // Show comment notification if comments were hidden
        if (!showAllComments && issue.Journals != null)
        {
            var journalsWithNotes = issue.Journals.Where(j => !string.IsNullOrWhiteSpace(j.Notes)).Count();
            if (journalsWithNotes > 1)
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[grey]Use --comments to view the full conversation[/]");
                showedNotification = true;
            }
        }

        // Show image notification if not displaying images
        if (!showImages)
        {
            if (showedNotification)
            {
                AnsiConsole.WriteLine();
            }
            CheckAndNotifyImageOption(issue);
        }
    }

    public void FormatAttachments(List<Attachment> attachments)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("Filename");
        table.AddColumn("Size");
        table.AddColumn("Type");
        table.AddColumn("Author");
        table.AddColumn("Created");

        foreach (var attachment in attachments)
        {
            table.AddRow(
                $"#{attachment.Id}",
                TerminalText.Escape(attachment.Filename),
                FormatFileSize(attachment.Filesize),
                TerminalText.Escape(attachment.ContentType),
                TerminalText.Escape(attachment.Author?.Name ?? "Unknown"),
                _timeHelper.FormatTime(attachment.CreatedOn, _timeFormat)
            );
        }

        AnsiConsole.Write(table);
    }

    public void FormatAttachmentDetails(Attachment attachment)
    {
        FormatAttachmentDetails(attachment, false);
    }

    public void FormatAttachmentDetails(Attachment attachment, bool showImages)
    {
        var panel = new Panel($"[bold]Attachment #{attachment.Id}[/]")
            .BorderColor(Color.Blue)
            .Header($"[blue]{TerminalText.Escape(attachment.Filename)}[/]");

        var grid = new Grid()
            .AddColumn()
            .AddColumn();

        grid.AddRow("[bold]Filename:[/]", TerminalText.Escape(attachment.Filename));
        grid.AddRow("[bold]Size:[/]", FormatFileSize(attachment.Filesize));
        grid.AddRow("[bold]Type:[/]", TerminalText.Escape(attachment.ContentType));

        if (!string.IsNullOrEmpty(attachment.Description))
        {
            grid.AddRow("[bold]Description:[/]", TerminalText.Escape(attachment.Description));
        }

        if (attachment.Author != null)
        {
            grid.AddRow("[bold]Author:[/]", TerminalText.Escape(attachment.Author.DisplayName));
        }

        grid.AddRow("[bold]Created:[/]", _timeHelper.FormatTime(attachment.CreatedOn, _timeFormat));
        grid.AddRow("[bold]URL:[/]", TerminalText.Escape(attachment.ContentUrl));

        AnsiConsole.Write(panel);
        AnsiConsole.WriteLine();
        AnsiConsole.Write(grid);

        // 画像ファイルの場合はSixelでインライン表示 (showImagesがtrueの場合のみ)
        if (IsImageType(attachment.ContentType))
        {
            if (showImages)
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[bold]Preview:[/]");

                if (_apiClient != null)
                {
                    SixelImageRenderer.RenderActualImage(
                        _apiClient,
                        attachment.ContentUrl,
                        attachment.Filename,
                        200 // 最大幅を200ピクセルに設定
                    );
                }
                AnsiConsole.WriteLine();
            }
            else
            {
                // Show notification at the end
            }
        }

        // Show image notification at the end if not displaying images
        if (!showImages && IsImageType(attachment.ContentType))
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[dim]💡 This is an image attachment. Use --image option to display preview (requires DEC Sixel graphics compatible terminal).[/]");
        }
    }

    private static string FormatDate(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "Not set";

    private static string FormatFileSize(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int order = 0;

        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size = size / 1024;
        }

        return $"{size:0.##} {sizes[order]}";
    }


    private void CheckAndNotifyImageOption(Issue issue)
    {
        if (_apiClient == null || issue.Attachments == null || issue.Attachments.Count == 0)
        {
            return;
        }

        // Check for inline images in description
        var imageReferences = _imageDetector.DetectImageReferences(issue.Description);
        if (imageReferences.Count > 0)
        {
            var imageAttachments = _imageDetector.FindMatchingAttachments(issue.Attachments, imageReferences);
            if (imageAttachments.Count > 0)
            {
                AnsiConsole.MarkupLine("[dim]💡 This issue contains inline images. Use --image option to display them (requires DEC Sixel graphics compatible terminal).[/]");
                return;
            }
        }

        // Check for inline images in journal notes
        if (issue.Journals != null)
        {
            foreach (var journal in issue.Journals)
            {
                if (!string.IsNullOrWhiteSpace(journal.Notes))
                {
                    var journalImageRefs = _imageDetector.DetectImageReferences(journal.Notes);
                    if (journalImageRefs.Count > 0)
                    {
                        var journalImageAttachments = _imageDetector.FindMatchingAttachments(issue.Attachments, journalImageRefs);
                        if (journalImageAttachments.Count > 0)
                        {
                            AnsiConsole.MarkupLine("[dim]💡 This issue contains inline images in comments. Use --image option to display them (requires DEC Sixel graphics compatible terminal).[/]");
                            return;
                        }
                    }
                }
            }
        }
    }


    private static bool IsImageType(string contentType)
    {
        return contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
    }

    private void RenderTextWithColoredHeaders(string? text, List<Attachment>? attachments = null, bool showImages = false, string indent = "")
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var lines = TerminalText.Sanitize(text).Split('\n');
        foreach (var line in lines)
        {
            var trimmedLine = line.TrimStart();

            // Check for markdown headers
            if (trimmedLine.StartsWith("###"))
            {
                var headerText = trimmedLine.Substring(3).Trim();
                AnsiConsole.MarkupLine($"{indent}[green]### {TerminalText.Escape(headerText)}[/]");
            }
            else if (trimmedLine.StartsWith("##"))
            {
                var headerText = trimmedLine.Substring(2).Trim();
                AnsiConsole.MarkupLine($"{indent}[green]## {TerminalText.Escape(headerText)}[/]");
            }
            else if (trimmedLine.StartsWith("#"))
            {
                var headerText = trimmedLine.Substring(1).Trim();
                AnsiConsole.MarkupLine($"{indent}[green]# {TerminalText.Escape(headerText)}[/]");
            }
            else
            {
                // For regular lines, check if we need to render inline images
                if (attachments != null && showImages && (_imageDetector.DetectImageReferences(line).Count > 0))
                {
                    AnsiConsole.Write(indent);
                    _inlineImageRenderer.RenderTextWithInlineImages(line, attachments, showImages);
                }
                else
                {
                    AnsiConsole.WriteLine($"{indent}{line}");
                }
            }
        }
    }

    public void FormatUsers(List<User> users, bool showAllDetails = false)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("LOGIN");
        table.AddColumn("NAME");
        if (showAllDetails)
        {
            table.AddColumn("EMAIL");
        }
        table.AddColumn("CREATED");

        foreach (var user in users)
        {
            if (showAllDetails)
            {
                table.AddRow(
                    user.Id.ToString(),
                    TerminalText.Escape(user.Login ?? string.Empty),
                    TerminalText.Escape(user.DisplayName),
                    TerminalText.Escape(user.Email ?? string.Empty),
                    user.CreatedOn.HasValue ? _timeHelper.FormatTime(user.CreatedOn.Value, _timeFormat) : string.Empty
                );
            }
            else
            {
                table.AddRow(
                    user.Id.ToString(),
                    TerminalText.Escape(user.Login ?? string.Empty),
                    TerminalText.Escape(user.DisplayName),
                    user.CreatedOn.HasValue ? _timeHelper.FormatTime(user.CreatedOn.Value, _timeFormat) : string.Empty
                );
            }
        }

        AnsiConsole.Write(table);
    }

    public void FormatProjects(List<Project> projects)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("IDENTIFIER");
        table.AddColumn("NAME");
        table.AddColumn("DESCRIPTION");
        table.AddColumn("CREATED");

        foreach (var project in projects)
        {
            table.AddRow(
                project.Id.ToString(),
                TerminalText.Escape(project.Identifier ?? string.Empty),
                TerminalText.Escape(project.Name),
                TerminalText.Escape(project.Description ?? string.Empty),
                project.CreatedOn.HasValue ? _timeHelper.FormatTime(project.CreatedOn.Value, _timeFormat) : string.Empty
            );
        }

        AnsiConsole.Write(table);
    }

    public void FormatIssueStatuses(List<IssueStatus> statuses)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("NAME");
        table.AddColumn("CLOSED");
        table.AddColumn("DEFAULT");

        foreach (var status in statuses)
        {
            table.AddRow(
                status.Id.ToString(),
                TerminalText.Escape(status.Name),
                status.IsClosed.GetValueOrDefault() ? "Yes" : "No",
                status.IsDefault.GetValueOrDefault() ? "Yes" : "No"
            );
        }

        AnsiConsole.Write(table);
    }

    public void FormatPriorities(List<Priority> priorities)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("NAME");

        foreach (var priority in priorities)
        {
            table.AddRow(
                priority.Id.ToString(),
                TerminalText.Escape(priority.Name)
            );
        }

        AnsiConsole.Write(table);
    }

    public void FormatVersions(List<TargetVersion> versions)
    {
        var table = new Table();
        table.AddColumn("ID");
        table.AddColumn("NAME");
        table.AddColumn("STATUS");

        foreach (var version in versions)
        {
            table.AddRow(
                version.Id.ToString(),
                TerminalText.Escape(version.Name),
                TerminalText.Escape(version.Status ?? "")
            );
        }

        AnsiConsole.Write(table);
    }
}
