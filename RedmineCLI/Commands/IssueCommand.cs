using System.CommandLine;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading;

using Microsoft.Extensions.Logging;

using RedmineCLI.Exceptions;
using RedmineCLI.Formatters;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Utils;

using Spectre.Console;

namespace RedmineCLI.Commands;

public class IssueCommand
{
    private readonly IRedmineService _redmineService;
    private readonly IConfigService _configService;
    private readonly ITableFormatter _tableFormatter;
    private readonly IJsonFormatter _jsonFormatter;
    private readonly ILogger<IssueCommand> _logger;

    public IssueCommand(
        IRedmineService redmineService,
        IConfigService configService,
        ITableFormatter tableFormatter,
        IJsonFormatter jsonFormatter,
        ILogger<IssueCommand> logger)
    {
        _redmineService = redmineService;
        _configService = configService;
        _tableFormatter = tableFormatter;
        _jsonFormatter = jsonFormatter;
        _logger = logger;
    }

    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(IssueCommand))]
    public static Command Create(
        IRedmineService redmineService,
        IConfigService configService,
        ITableFormatter tableFormatter,
        IJsonFormatter jsonFormatter,
        ILogger<IssueCommand> logger)
    {
        var command = new Command("issue", "Manage Redmine issues");
        var issueCommand = new IssueCommand(redmineService, configService, tableFormatter, jsonFormatter, logger);

        var listCommand = new Command("list", "List issues with optional filters");
        listCommand.Aliases.Add("ls");

        var assigneeOption = new Option<string?>("--assignee") { Description = "Filter by assignee (username, ID, or @me)" };
        assigneeOption.Aliases.Add("-a");
        var statusOption = new Option<string?>("--status") { Description = "Filter by status (open, closed, all, or status ID)" };
        statusOption.Aliases.Add("-s");
        var projectOption = new Option<string?>("--project") { Description = "Filter by project (identifier or ID)" };
        projectOption.Aliases.Add("-p");
        var priorityOption = new Option<string?>("--priority") { Description = "Filter by priority (name or ID)" };
        var limitOption = new Option<int?>("--limit") { Description = "Limit number of results (default: page_size setting, 30)" };
        limitOption.Aliases.Add("-L");
        var offsetOption = new Option<int?>("--offset") { Description = "Offset for pagination" };
        // 未指定 (null) の場合は output_format の設定に従う。--json=false で表形式に戻せる。
        var jsonOption = new Option<bool?>("--json") { Description = "Output in JSON format (default: output_format setting)" };
        var webOption = new Option<bool>("--web") { Description = "Open in web browser" };
        webOption.Aliases.Add("-w");
        var absoluteTimeOption = new Option<bool>("--absolute-time") { Description = "Display absolute time instead of relative time" };
        var searchOption = new Option<string?>("--search") { Description = "Search in issue titles and descriptions" };
        searchOption.Aliases.Add("-q");
        var sortOption = new Option<string?>("--sort") { Description = "Sort by field (e.g., updated_on:desc, priority:desc,id)" };
        var authorOption = new Option<string?>("--author") { Description = "Filter by author (username, ID, or @me)" };
        var targetVersionOption = new Option<string?>("--target-version") { Description = "Filter by target version (ID, or name with --project)" };
        targetVersionOption.Aliases.Add("--version");

        listCommand.Add(assigneeOption);
        listCommand.Add(statusOption);
        listCommand.Add(projectOption);
        listCommand.Add(priorityOption);
        listCommand.Add(limitOption);
        listCommand.Add(offsetOption);
        listCommand.Add(jsonOption);
        listCommand.Add(webOption);
        listCommand.Add(absoluteTimeOption);
        listCommand.Add(searchOption);
        listCommand.Add(sortOption);
        listCommand.Add(authorOption);
        listCommand.Add(targetVersionOption);

        listCommand.SetAction(async (parseResult) =>
        {
            var assignee = parseResult.GetValue(assigneeOption);
            var status = parseResult.GetValue(statusOption);
            var project = parseResult.GetValue(projectOption);
            var priority = parseResult.GetValue(priorityOption);
            var limit = parseResult.GetValue(limitOption);
            var offset = parseResult.GetValue(offsetOption);
            var json = parseResult.GetValue(jsonOption);
            var web = parseResult.GetValue(webOption);
            var absoluteTime = parseResult.GetValue(absoluteTimeOption);
            var search = parseResult.GetValue(searchOption);
            var sort = parseResult.GetValue(sortOption);
            var author = parseResult.GetValue(authorOption);
            var targetVersion = parseResult.GetValue(targetVersionOption);

            var options = new IssueListOptions
            {
                Assignee = assignee,
                Status = status,
                Project = project,
                Limit = limit,
                Offset = offset,
                Json = json,
                Web = web,
                AbsoluteTime = absoluteTime,
                Search = search,
                Sort = sort,
                Priority = priority,
                Author = author,
                TargetVersion = targetVersion
            };

            Environment.ExitCode = await issueCommand.ListAsync(options, CancellationToken.None);
        });

        command.Add(listCommand);

        // View command
        var viewCommand = new Command("view", "View issue details");
        var idArgument = new Argument<int>("ID");
        idArgument.Description = "Issue ID";
        var viewJsonOption = new Option<bool>("--json") { Description = "Output in JSON format" };
        var viewWebOption = new Option<bool>("--web") { Description = "Open in web browser" };
        viewWebOption.Aliases.Add("-w");
        var viewAbsoluteTimeOption = new Option<bool>("--absolute-time") { Description = "Display absolute time instead of relative time" };
        var viewImageOption = new Option<bool>("--image") { Description = "Display inline images using Sixel protocol" };
        var viewCommentsOption = new Option<bool>("--comments") { Description = "Show all comments (default: show only the latest comment)" };
        viewCommentsOption.Aliases.Add("-c");

        viewCommand.Add(idArgument);
        viewCommand.Add(viewJsonOption);
        viewCommand.Add(viewWebOption);
        viewCommand.Add(viewAbsoluteTimeOption);
        viewCommand.Add(viewImageOption);
        viewCommand.Add(viewCommentsOption);

        viewCommand.SetAction(async (parseResult) =>
        {
            var id = parseResult.GetValue(idArgument);
            var json = parseResult.GetValue(viewJsonOption);
            var web = parseResult.GetValue(viewWebOption);
            var absoluteTime = parseResult.GetValue(viewAbsoluteTimeOption);
            var showImages = parseResult.GetValue(viewImageOption);
            var showAllComments = parseResult.GetValue(viewCommentsOption);

            Environment.ExitCode = await issueCommand.ViewAsync(id, json, web, absoluteTime, showImages, showAllComments, CancellationToken.None);
        });

        command.Add(viewCommand);

        // Create command
        var createCommand = new Command("create", "Create a new issue");
        var createProjectOption = new Option<string?>("--project") { Description = "Project identifier or ID" };
        createProjectOption.Aliases.Add("-p");
        var createTitleOption = new Option<string?>("--title") { Description = "Issue title/subject" };
        createTitleOption.Aliases.Add("-t");
        createTitleOption.Aliases.Add("--subject");
        var createDescriptionOption = new Option<string?>("--description") { Description = "Issue description" };
        createDescriptionOption.Aliases.Add("-d");
        var createAssigneeOption = new Option<string?>("--assignee") { Description = "Assignee (username, ID, or @me)" };
        createAssigneeOption.Aliases.Add("-a");
        var createWebOption = new Option<bool>("--web") { Description = "Open new issue page in web browser" };
        createWebOption.Aliases.Add("-w");

        createCommand.Add(createProjectOption);
        createCommand.Add(createTitleOption);
        createCommand.Add(createDescriptionOption);
        createCommand.Add(createAssigneeOption);
        createCommand.Add(createWebOption);

        var createTrackerOption = new Option<string?>("--tracker") { Description = "Tracker (name or ID)" };
        var createPriorityOption = new Option<string?>("--priority") { Description = "Priority (name or ID)" };
        var createVersionOption = new Option<string?>("--version") { Description = "Target version (name or ID)" };
        var createJsonOption = new Option<bool>("--json") { Description = "Output in JSON format" };
        createCommand.Add(createTrackerOption);
        createCommand.Add(createPriorityOption);
        createCommand.Add(createVersionOption);
        createCommand.Add(createJsonOption);

        createCommand.SetAction(async (parseResult) =>
        {
            var project = parseResult.GetValue(createProjectOption);
            var title = parseResult.GetValue(createTitleOption);
            var description = parseResult.GetValue(createDescriptionOption);
            var assignee = parseResult.GetValue(createAssigneeOption);
            var web = parseResult.GetValue(createWebOption);

            Environment.ExitCode = await issueCommand.CreateAsync(
                project, title, description, assignee, web, CancellationToken.None,
                new IssueAdditionalFields(
                    Tracker: parseResult.GetValue(createTrackerOption),
                    Priority: parseResult.GetValue(createPriorityOption),
                    Version: parseResult.GetValue(createVersionOption)),
                parseResult.GetValue(createJsonOption));
        });

        command.Add(createCommand);

        // Edit command
        var editCommand = new Command("edit", "Edit an existing issue");
        var editIdArgument = new Argument<int>("ID");
        editIdArgument.Description = "Issue ID";
        var editTitleOption = new Option<string?>("--title") { Description = "New title for the issue" };
        editTitleOption.Aliases.Add("-t");
        editTitleOption.Aliases.Add("--subject");
        var editStatusOption = new Option<string?>("--status") { Description = "New status" };
        editStatusOption.Aliases.Add("-s");
        var editAddAssigneeOption = new Option<string?>("--add-assignee") { Description = "New assignee (username, ID, or @me; an empty string removes the assignee)" };
        editAddAssigneeOption.Aliases.Add("--assignee");
        var editRemoveAssigneeOption = new Option<bool>("--remove-assignee") { Description = "Remove assignee" };
        var editDoneRatioOption = new Option<int?>("--done-ratio") { Description = "Progress percentage (0-100)" };
        var editBodyOption = new Option<string?>("--description") { Description = "New description text" };
        editBodyOption.Aliases.Add("-d");
        var editBodyFileOption = new Option<string?>("--description-file") { Description = "Read description from file (use '-' for stdin)" };
        editBodyFileOption.Aliases.Add("-D");
        var editWebOption = new Option<bool>("--web") { Description = "Open edit page in web browser" };
        editWebOption.Aliases.Add("-w");

        editCommand.Add(editIdArgument);
        editCommand.Add(editTitleOption);
        editCommand.Add(editStatusOption);
        editCommand.Add(editAddAssigneeOption);
        editCommand.Add(editRemoveAssigneeOption);
        editCommand.Add(editDoneRatioOption);
        editCommand.Add(editBodyOption);
        editCommand.Add(editBodyFileOption);
        editCommand.Add(editWebOption);

        var editPriorityOption = new Option<string?>("--priority") { Description = "New priority (name or ID)" };
        var editVersionOption = new Option<string?>("--version") { Description = "New target version (name or ID)" };
        var editNotesOption = new Option<string?>("--notes") { Description = "Add a comment with the update" };
        var editJsonOption = new Option<bool>("--json") { Description = "Output in JSON format" };
        editCommand.Add(editPriorityOption);
        editCommand.Add(editVersionOption);
        editCommand.Add(editNotesOption);
        editCommand.Add(editJsonOption);

        editCommand.SetAction(async (parseResult) =>
        {
            var id = parseResult.GetValue(editIdArgument);
            var title = parseResult.GetValue(editTitleOption);
            var status = parseResult.GetValue(editStatusOption);
            var addAssignee = parseResult.GetValue(editAddAssigneeOption);
            var removeAssignee = parseResult.GetValue(editRemoveAssigneeOption);
            var doneRatio = parseResult.GetValue(editDoneRatioOption);
            var body = parseResult.GetValue(editBodyOption);
            var bodyFile = parseResult.GetValue(editBodyFileOption);
            var web = parseResult.GetValue(editWebOption);

            // Validate that both assignee options are not set
            if (!string.IsNullOrEmpty(addAssignee) && removeAssignee)
            {
                ErrorConsole.Error("Cannot use both --add-assignee and --remove-assignee at the same time");
                Environment.ExitCode = 1;
                return;
            }

            // Handle assignee parameter
            string? assignee = addAssignee;
            if (removeAssignee || addAssignee == "")
            {
                assignee = "__REMOVE__";
            }

            Environment.ExitCode = await issueCommand.EditAsync(
                id, title, status, assignee, doneRatio, body, bodyFile, web, CancellationToken.None,
                new IssueAdditionalFields(
                    Priority: parseResult.GetValue(editPriorityOption),
                    Version: parseResult.GetValue(editVersionOption),
                    Notes: parseResult.GetValue(editNotesOption)),
                parseResult.GetValue(editJsonOption));
        });

        command.Add(editCommand);

        // Comment command
        var commentCommand = new Command("comment", "Add a comment to an issue and/or update its attributes");
        var commentIdArgument = new Argument<int>("ID");
        commentIdArgument.Description = "Issue ID";
        var commentMessageOption = new Option<string?>("--message") { Description = "Comment text" };
        commentMessageOption.Aliases.Add("-m");
        var commentTitleOption = new Option<string?>("--title") { Description = "New title for the issue" };
        commentTitleOption.Aliases.Add("-t");
        var commentStatusOption = new Option<string?>("--status") { Description = "New status" };
        commentStatusOption.Aliases.Add("-s");
        var commentDoneRatioOption = new Option<int?>("--done-ratio") { Description = "Progress percentage (0-100)" };
        var commentBodyOption = new Option<string?>("--description") { Description = "New description text" };
        commentBodyOption.Aliases.Add("-d");
        var commentBodyFileOption = new Option<string?>("--description-file") { Description = "Read description from file (use '-' for stdin)" };
        commentBodyFileOption.Aliases.Add("-D");
        var commentAddAssigneeOption = new Option<string?>("--add-assignee") { Description = "New assignee (username, ID, or @me)" };
        var commentRemoveAssigneeOption = new Option<bool>("--remove-assignee") { Description = "Remove assignee" };

        commentCommand.Add(commentIdArgument);
        commentCommand.Add(commentMessageOption);
        commentCommand.Add(commentTitleOption);
        commentCommand.Add(commentStatusOption);
        commentCommand.Add(commentDoneRatioOption);
        commentCommand.Add(commentBodyOption);
        commentCommand.Add(commentBodyFileOption);
        commentCommand.Add(commentAddAssigneeOption);
        commentCommand.Add(commentRemoveAssigneeOption);

        commentCommand.SetAction(async (parseResult) =>
        {
            var id = parseResult.GetValue(commentIdArgument);
            var message = parseResult.GetValue(commentMessageOption);
            var title = parseResult.GetValue(commentTitleOption);
            var status = parseResult.GetValue(commentStatusOption);
            var doneRatio = parseResult.GetValue(commentDoneRatioOption);
            var body = parseResult.GetValue(commentBodyOption);
            var bodyFile = parseResult.GetValue(commentBodyFileOption);
            var addAssignee = parseResult.GetValue(commentAddAssigneeOption);
            var removeAssignee = parseResult.GetValue(commentRemoveAssigneeOption);

            // Validate that both assignee options are not set
            if (!string.IsNullOrEmpty(addAssignee) && removeAssignee)
            {
                ErrorConsole.Error("Cannot use both --add-assignee and --remove-assignee at the same time");
                Environment.ExitCode = 1;
                return;
            }

            // Handle assignee parameter
            string? assignee = addAssignee;
            if (removeAssignee)
            {
                assignee = "__REMOVE__";
            }

            var options = new IssueCommentOptions
            {
                IssueId = id,
                Message = message,
                Title = title,
                Status = status,
                DoneRatio = doneRatio,
                Description = body,
                DescriptionFile = bodyFile,
                Assignee = assignee
            };

            Environment.ExitCode = await issueCommand.CommentAsync(options, CancellationToken.None);
        });

        command.Add(commentCommand);

        // Close command
        var closeCommand = new Command("close", "Close issues");
        var closeIdsArgument = new Argument<int[]>("IDs");
        closeIdsArgument.Description = "Issue IDs to close";
        closeIdsArgument.Arity = ArgumentArity.OneOrMore;
        var closeMessageOption = new Option<string?>("--message") { Description = "Add a comment when closing" };
        closeMessageOption.Aliases.Add("-m");
        closeMessageOption.Aliases.Add("--comment");
        var closeStatusOption = new Option<string?>("--status") { Description = "Specific status to use for closing" };
        closeStatusOption.Aliases.Add("-s");
        var closeDoneRatioOption = new Option<int?>("--done-ratio") { Description = "Progress percentage (default: 100)" };
        closeDoneRatioOption.Aliases.Add("-d");
        var closeJsonOption = new Option<bool>("--json") { Description = "Output in JSON format" };

        closeCommand.Add(closeIdsArgument);
        closeCommand.Add(closeMessageOption);
        closeCommand.Add(closeStatusOption);
        closeCommand.Add(closeDoneRatioOption);
        closeCommand.Add(closeJsonOption);

        closeCommand.SetAction(async (parseResult) =>
        {
            var ids = parseResult.GetValue(closeIdsArgument) ?? Array.Empty<int>();
            var message = parseResult.GetValue(closeMessageOption);
            var status = parseResult.GetValue(closeStatusOption);
            var doneRatio = parseResult.GetValue(closeDoneRatioOption);
            var json = parseResult.GetValue(closeJsonOption);

            Environment.ExitCode = await issueCommand.CloseAsync(ids, message, status, doneRatio, json, CancellationToken.None);
        });

        command.Add(closeCommand);

        // Attachment command
        var attachmentCommand = new Command("attachment", "Manage issue attachments");

        // Attachment list subcommand
        var attachmentListCommand = new Command("list", "List attachments of an issue");
        var attachmentListIdArgument = new Argument<int>("ID");
        attachmentListIdArgument.Description = "Issue ID";
        var attachmentListJsonOption = new Option<bool>("--json") { Description = "Output in JSON format" };

        attachmentListCommand.Add(attachmentListIdArgument);
        attachmentListCommand.Add(attachmentListJsonOption);

        attachmentListCommand.SetAction(async (parseResult) =>
        {
            var id = parseResult.GetValue(attachmentListIdArgument);
            var json = parseResult.GetValue(attachmentListJsonOption);

            Environment.ExitCode = await issueCommand.ListAttachmentsAsync(id, json, CancellationToken.None);
        });

        attachmentCommand.Add(attachmentListCommand);

        // Attachment download subcommand
        var attachmentDownloadCommand = new Command("download", "Download attachments from an issue");
        var attachmentDownloadIdArgument = new Argument<int>("ID");
        attachmentDownloadIdArgument.Description = "Issue ID";
        var attachmentDownloadAllOption = new Option<bool>("--all") { Description = "Download all attachments" };
        var attachmentDownloadOutputOption = new Option<string?>("--output") { Description = "Output directory (default: current directory)" };
        attachmentDownloadOutputOption.Aliases.Add("-o");

        attachmentDownloadCommand.Add(attachmentDownloadIdArgument);
        attachmentDownloadCommand.Add(attachmentDownloadAllOption);
        attachmentDownloadCommand.Add(attachmentDownloadOutputOption);

        attachmentDownloadCommand.SetAction(async (parseResult) =>
        {
            var id = parseResult.GetValue(attachmentDownloadIdArgument);
            var all = parseResult.GetValue(attachmentDownloadAllOption);
            var output = parseResult.GetValue(attachmentDownloadOutputOption);

            Environment.ExitCode = await issueCommand.DownloadAttachmentsAsync(id, all, output, CancellationToken.None);
        });

        attachmentCommand.Add(attachmentDownloadCommand);
        command.Add(attachmentCommand);

        return command;
    }

    public async Task<int> ListAsync(
        string? assignee,
        string? status,
        string? project,
        int? limit,
        int? offset,
        bool json,
        bool web,
        bool absoluteTime,
        string? search,
        string? sort,
        string? priority,
        string? author,
        CancellationToken cancellationToken)
    {
        return await ListAsyncCore(assignee, status, project, limit, offset, json ? true : null, web, absoluteTime, search, sort, priority, author, null, cancellationToken);
    }

    private async Task<int> ListAsyncCore(
        string? assignee,
        string? status,
        string? project,
        int? limit,
        int? offset,
        bool? jsonOption,
        bool web,
        bool absoluteTime,
        string? search,
        string? sort,
        string? priority,
        string? author,
        string? targetVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Listing issues with filters - Assignee: {Assignee}, Status: {Status}, Project: {Project}, Priority: {Priority}, Author: {Author}, Search: {Search}, Sort: {Sort}",
                assignee, status, project, priority, author, search, sort);

            var preferences = (await _configService.LoadConfigAsync()).Preferences;
            var json = jsonOption ?? preferences.DefaultFormat.Equals("json", StringComparison.OrdinalIgnoreCase);
            var effectiveLimit = limit ?? preferences.PageSize;

            // Handle @me special value
            assignee = await ResolveAssigneeAsync(assignee, cancellationToken);

            // Handle author resolution
            author = await ResolveAuthorAsync(author, cancellationToken);

            // Handle project name to identifier resolution
            project = await ResolveProjectAsync(project, cancellationToken);

            // Handle status resolution
            string? statusFilter = await ResolveStatusAsync(status, cancellationToken);

            // Handle priority resolution
            string? priorityFilter = await ResolvePriorityAsync(priority, cancellationToken);

            // Handle target version resolution
            string? targetVersionFilter = await ResolveTargetVersionAsync(targetVersion, project, cancellationToken);

            // Validate sort parameter if provided
            if (!string.IsNullOrEmpty(sort))
            {
                if (!IsValidSortParameter(sort))
                {
                    ErrorConsole.Error($"Invalid sort parameter: {sort}");
                    ErrorConsole.Hint("Valid fields: id, subject, status, priority, author, assigned_to, updated_on, created_on, start_date, due_date, done_ratio, category, fixed_version");
                    ErrorConsole.Hint("Format: field or field:asc or field:desc (e.g., updated_on:desc or priority:desc,id)");
                    return 1;
                }
            }

            List<Issue> issues;

            // Use search API if search parameter is provided
            if (!string.IsNullOrEmpty(search))
            {
                // Handle --web option for search
                if (web)
                {
                    return await OpenInBrowserAsync(
                        profile => BuildSearchUrl(profile.Url, search, assignee, statusFilter, project),
                        "search results",
                        cancellationToken);
                }

                issues = await _redmineService.SearchIssuesAsync(
                    search,
                    assignee,
                    statusFilter,
                    project,
                    effectiveLimit,
                    offset,
                    sort,
                    cancellationToken);
            }
            else
            {
                var filter = new IssueFilter
                {
                    AssignedToId = assignee,
                    StatusId = statusFilter,
                    ProjectId = project,
                    PriorityId = priorityFilter,
                    AuthorId = author,
                    FixedVersionId = targetVersionFilter,
                    Limit = effectiveLimit,
                    Offset = offset,
                    Sort = sort
                };

                // If no filters are specified, default to open issues
                if (string.IsNullOrEmpty(assignee) && string.IsNullOrEmpty(status) && string.IsNullOrEmpty(project) && string.IsNullOrEmpty(priority))
                {
                    filter.StatusId = "open";
                }

                // Handle --web option for normal list
                if (web)
                {
                    return await OpenInBrowserAsync(
                        profile => BuildIssuesUrl(profile.Url, filter),
                        "issues",
                        cancellationToken);
                }

                issues = await _redmineService.GetIssuesAsync(filter, cancellationToken);
            }

            if (json)
            {
                _jsonFormatter.FormatIssues(issues);
            }
            else
            {
                // Determine time format
                TimeFormat timeFormat = TimeFormat.Relative;

                if (absoluteTime)
                {
                    timeFormat = TimeFormat.Absolute;
                }
                else
                {
                    // Check config setting
                    timeFormat = preferences.Time.Format.ToLower() switch
                    {
                        "absolute" => TimeFormat.Absolute,
                        "utc" => TimeFormat.Utc,
                        _ => TimeFormat.Relative
                    };
                }

                _tableFormatter.SetTimeFormat(timeFormat);
                _tableFormatter.FormatIssues(issues);
            }

            return 0;
        }
        catch (ValidationException ex)
        {
            _logger.LogError(ex, "Validation error while listing issues");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "API error while listing issues");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while listing issues");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// チケット一覧を表示する（新しいオーバーロード）
    /// </summary>
    /// <param name="options">一覧表示オプション</param>
    /// <param name="cancellationToken">キャンセルトークン</param>
    /// <returns>終了コード</returns>
    public async Task<int> ListAsync(IssueListOptions options, CancellationToken cancellationToken)
    {
        return await ListAsyncCore(
            options.Assignee,
            options.Status,
            options.Project,
            options.Limit,
            options.Offset,
            options.Json,
            options.Web,
            options.AbsoluteTime,
            options.Search,
            options.Sort,
            options.Priority,
            options.Author,
            options.TargetVersion,
            cancellationToken);
    }

    private static string BuildIssuesUrl(string baseUrl, IssueFilter filter)
    {
        var url = $"{baseUrl.TrimEnd('/')}/issues";
        var queryParams = new List<string>();

        // Add set_filter=1 if any filter is specified
        bool hasFilter = !string.IsNullOrEmpty(filter.AssignedToId) ||
                        !string.IsNullOrEmpty(filter.StatusId) ||
                        !string.IsNullOrEmpty(filter.ProjectId);

        if (hasFilter)
        {
            queryParams.Add("set_filter=1");
        }

        if (!string.IsNullOrEmpty(filter.AssignedToId))
        {
            if (filter.AssignedToId == "me" || int.TryParse(filter.AssignedToId, out _))
            {
                queryParams.Add($"assigned_to_id={filter.AssignedToId}");
            }
            else
            {
                queryParams.Add($"assigned_to_id={Uri.EscapeDataString(filter.AssignedToId)}");
            }
        }

        if (!string.IsNullOrEmpty(filter.StatusId))
        {
            if (filter.StatusId == "open")
            {
                queryParams.Add("status_id=o"); // Redmine's open status parameter
            }
            else if (filter.StatusId == "closed")
            {
                queryParams.Add("status_id=c"); // Redmine's closed status parameter
            }
            else
            {
                queryParams.Add($"status_id={Uri.EscapeDataString(filter.StatusId)}");
            }
        }

        if (!string.IsNullOrEmpty(filter.ProjectId))
        {
            queryParams.Add($"project_id={Uri.EscapeDataString(filter.ProjectId)}");
        }

        if (filter.Limit.HasValue)
        {
            queryParams.Add($"per_page={filter.Limit.Value}");
        }

        if (filter.Offset.HasValue)
        {
            var page = (filter.Offset.Value / (filter.Limit ?? 25)) + 1;
            queryParams.Add($"page={page}");
        }

        if (queryParams.Count > 0)
        {
            url += "?" + string.Join("&", queryParams);
        }

        return url;
    }

    private static string BuildSearchUrl(string baseUrl, string searchQuery, string? assignee, string? status, string? project)
    {
        var url = $"{baseUrl.TrimEnd('/')}/search";
        var queryParams = new List<string>
        {
            $"q={Uri.EscapeDataString(searchQuery)}",
            "issues=1", // Search in issues
            "titles_only=0" // Search in titles and descriptions
        };

        // Add filters if specified
        if (!string.IsNullOrEmpty(assignee))
        {
            queryParams.Add($"assigned_to_id={Uri.EscapeDataString(assignee)}");
        }

        if (!string.IsNullOrEmpty(status))
        {
            if (status == "open")
            {
                queryParams.Add("open_issues=1");
            }
            else if (status == "closed")
            {
                queryParams.Add("open_issues=0");
            }
        }

        if (!string.IsNullOrEmpty(project))
        {
            queryParams.Add($"projects={Uri.EscapeDataString(project)}");
        }

        url += "?" + string.Join("&", queryParams);
        return url;
    }

    private static void OpenInBrowser(string url)
    {
        try
        {
            // Check if running under test runner
            var isRunningInTest = AppDomain.CurrentDomain.GetAssemblies()
                .Any(a => a.FullName?.Contains("testhost") == true ||
                         a.FullName?.Contains("Microsoft.TestPlatform") == true);

            // Check if browser opening is disabled (for testing)
            var disableBrowser = Environment.GetEnvironmentVariable("REDMINE_CLI_DISABLE_BROWSER");
            if (isRunningInTest ||
                (!string.IsNullOrEmpty(disableBrowser) &&
                (disableBrowser.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                 disableBrowser.Equals("1", StringComparison.OrdinalIgnoreCase))))
            {
                // Just log the URL instead of opening browser
                Console.WriteLine($"Browser opening disabled. URL: {url}");
                return;
            }

            // First, check if BROWSER environment variable is set
            var browserCommand = Environment.GetEnvironmentVariable("BROWSER");
            if (!string.IsNullOrEmpty(browserCommand))
            {
                // Replace %s with the URL, or append URL if %s is not present
                if (browserCommand.Contains("%s"))
                {
                    browserCommand = browserCommand.Replace("%s", url);
                    var parts = browserCommand.Split(' ', 2);
                    if (parts.Length > 1)
                    {
                        Process.Start(parts[0], parts[1]);
                    }
                    else
                    {
                        Process.Start(parts[0]);
                    }
                }
                else
                {
                    Process.Start(browserCommand, url);
                }
                return;
            }

            Process.Start(CreateBrowserStartInfo(url));
        }
        catch (Exception ex)
        {
            ErrorConsole.Warning($"Could not open browser automatically. Please open this URL manually: {url}");
            ErrorConsole.Hint(ex.Message);
        }
    }

    internal static ProcessStartInfo CreateBrowserStartInfo(string url)
    {
        // シェルに URL を解釈させると、URL 内の記号がコマンドとして実行されうる
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo(url) { UseShellExecute = true };

        return new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [url]);
    }

    private async Task<int> OpenInBrowserAsync(
        Func<Models.Profile, string> urlBuilder,
        string resourceType,
        CancellationToken cancellationToken)
    {
        var profile = await _configService.GetActiveProfileAsync();
        if (profile == null)
        {
            ErrorConsole.Error("No active profile found. Please run 'redmine auth login' first.");
            return 1;
        }

        var url = urlBuilder(profile);

        // OS に渡す URL は、実行ファイルや他のアプリを起動しうるため HTTP と HTTPS に限る
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorConsole.Error($"Only HTTP and HTTPS URLs can be opened in the browser: {url}");
            return 1;
        }

        url = uri.AbsoluteUri;
        _logger.LogDebug("Opening {ResourceType} in browser: {Url}", resourceType, url);
        OpenInBrowser(url);
        AnsiConsole.MarkupLine($"[green]Opening {resourceType} in browser: {TerminalText.Escape(url)}[/]");
        return 0;
    }

    public async Task<int> ViewAsync(int issueId, bool json, bool web, bool absoluteTime, bool showImages, bool showAllComments, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Viewing issue {IssueId}", issueId);

            // Handle web option
            if (web)
            {
                return await OpenInBrowserAsync(
                    profile => $"{profile.Url.TrimEnd('/')}/issues/{issueId}",
                    "issue",
                    cancellationToken);
            }

            // Fetch issue details with journals
            var issue = await _redmineService.GetIssueAsync(issueId, true, cancellationToken);

            // Format output
            if (json)
            {
                _jsonFormatter.FormatIssueDetails(issue);
            }
            else
            {
                // Determine time format
                TimeFormat timeFormat = TimeFormat.Relative;

                if (absoluteTime)
                {
                    timeFormat = TimeFormat.Absolute;
                }
                else
                {
                    // Check config setting
                    var config = await _configService.LoadConfigAsync();
                    if (config.Preferences?.Time?.Format != null)
                    {
                        timeFormat = config.Preferences.Time.Format.ToLower() switch
                        {
                            "absolute" => TimeFormat.Absolute,
                            "utc" => TimeFormat.Utc,
                            _ => TimeFormat.Relative
                        };
                    }
                }

                _tableFormatter.SetTimeFormat(timeFormat);
                _tableFormatter.FormatIssueDetails(issue, showImages, showAllComments);
            }

            return 0;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "API error while viewing issue {IssueId}", issueId);

            if (ex.StatusCode == 404)
            {
                ErrorConsole.Error($"Issue #{issueId} not found.");
            }
            else
            {
                ErrorConsole.Error(ex.Message);
            }
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while viewing issue {IssueId}", issueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    public async Task<int> CreateAsync(
        string? project,
        string? title,
        string? description,
        string? assignee,
        bool web,
        CancellationToken cancellationToken,
        IssueAdditionalFields? additionalFields = null,
        bool json = false)
    {
        try
        {
            _logger.LogDebug("Creating issue - Project: {Project}, Title: {Title}, Web: {Web}", project, title, web);

            // Handle --web option
            if (web)
            {
                return await OpenInBrowserAsync(
                    profile => BuildNewIssueUrl(profile.Url, project),
                    "new issue page",
                    cancellationToken);
            }

            // Interactive mode if no options provided
            if (!json && string.IsNullOrEmpty(project) && string.IsNullOrEmpty(title))
            {
                return await CreateInteractiveAsync(cancellationToken);
            }

            // Validate required fields
            if (string.IsNullOrEmpty(title))
            {
                ErrorConsole.Error("Title is required");
                return 1;
            }

            // Validate required fields
            if (string.IsNullOrEmpty(project))
            {
                ErrorConsole.Error("Project is required");
                return 1;
            }

            // Create the issue using RedmineService
            var createdIssue = await _redmineService.CreateIssueAsync(
                project,
                title,
                description,
                assignee,
                cancellationToken,
                additionalFields);

            if (json)
            {
                _jsonFormatter.FormatIssueDetails(createdIssue);
                return 0;
            }

            // Show success message with URL
            var profile = await _configService.GetActiveProfileAsync();
            if (profile != null)
            {
                var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{createdIssue.Id}";
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{createdIssue.Id} created: {TerminalText.Escape(createdIssue.Subject)}");
                AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{createdIssue.Id} created: {TerminalText.Escape(createdIssue.Subject)}");
            }

            return 0;
        }
        catch (ValidationException ex)
        {
            _logger.LogError(ex, "Validation error while creating issue");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "API error while creating issue");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while creating issue");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    // Overload for tests that use different signatures
    public Task<int> CreateAsync(int projectId, string title, string? description, string? assignee, CancellationToken cancellationToken)
    {
        return CreateAsync(projectId.ToString(), title, description, assignee, false, cancellationToken);
    }

    private async Task<int> CreateInteractiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            AnsiConsole.MarkupLine("[bold cyan]Create New Issue[/]");
            AnsiConsole.WriteLine();

            // Get projects list
            var projects = await _redmineService.GetProjectsAsync(cancellationToken);
            if (projects.Count == 0)
            {
                ErrorConsole.Error("No projects available");
                return 1;
            }

            // Project selection
            var selectedProject = AnsiConsole.Prompt(
                new SelectionPrompt<Project>()
                    .Title("Select a project:")
                    .PageSize(10)
                    .MoreChoicesText("[grey](Move up and down to reveal more projects)[/]")
                    .UseConverter(p => TerminalText.Escape($"{p.Name} ({p.Identifier})"))
                    .AddChoices(projects));

            // Title input
            var title = AnsiConsole.Prompt(
                new TextPrompt<string>("Enter issue title:")
                    .ValidationErrorMessage("[red]Title cannot be empty[/]")
                    .Validate(input =>
                    {
                        if (string.IsNullOrWhiteSpace(input))
                            return ValidationResult.Error("Title cannot be empty");
                        return ValidationResult.Success();
                    }));

            // Description input (optional)
            var description = AnsiConsole.Prompt(
                new TextPrompt<string>("Enter description [dim](optional)[/]:")
                    .AllowEmpty());

            // Assignee input (optional)
            var assignToMe = AnsiConsole.Confirm("Assign to yourself?", false);

            // Create the issue
            var issue = new Issue
            {
                Subject = title,
                Description = string.IsNullOrWhiteSpace(description) ? null : description,
                Project = selectedProject
            };

            if (assignToMe)
            {
                var currentUser = await _redmineService.GetCurrentUserAsync(cancellationToken);
                issue.AssignedTo = currentUser;
            }

            var createdIssue = await _redmineService.CreateIssueAsync(
                issue.Project.Identifier ?? issue.Project.Id.ToString(),
                issue.Subject,
                issue.Description,
                assignToMe ? "@me" : null,
                cancellationToken);

            // Show success message with URL
            var profile = await _configService.GetActiveProfileAsync();
            if (profile != null)
            {
                var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{createdIssue.Id}";
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{createdIssue.Id} created: {TerminalText.Escape(createdIssue.Subject)}");
                AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{createdIssue.Id} created: {TerminalText.Escape(createdIssue.Subject)}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during interactive issue creation");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    private static string BuildNewIssueUrl(string baseUrl, string? project)
    {
        var url = $"{baseUrl.TrimEnd('/')}/issues/new";

        if (!string.IsNullOrEmpty(project))
        {
            // If project is specified, add it as a query parameter
            url += $"?issue[project_id]={Uri.EscapeDataString(project)}";
        }

        return url;
    }

    private async Task<string?> ResolveAssigneeAsync(string? assignee, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(assignee))
            return null;

        if (assignee == "@me")
        {
            var currentUser = await _redmineService.GetCurrentUserAsync(cancellationToken);
            return currentUser.Id.ToString();
        }

        // 数値の場合はそのままIDとして返す
        if (int.TryParse(assignee, out _))
        {
            return assignee;
        }

        // 文字列の場合はユーザー名として扱い、ユーザーIDを検索する
        try
        {
            var users = await _redmineService.GetUsersAsync(null, cancellationToken);
            var matchedUser = users.FirstOrDefault(u =>
                u.DisplayName.Equals(assignee, StringComparison.OrdinalIgnoreCase) ||
                u.Login?.Equals(assignee, StringComparison.OrdinalIgnoreCase) == true ||
                (!string.IsNullOrEmpty(u.FirstName) && !string.IsNullOrEmpty(u.LastName) &&
                 ($"{u.FirstName} {u.LastName}".Equals(assignee, StringComparison.OrdinalIgnoreCase) ||
                  $"{u.LastName} {u.FirstName}".Equals(assignee, StringComparison.OrdinalIgnoreCase))));

            if (matchedUser != null)
            {
                _logger.LogDebug("Resolved assignee '{Assignee}' to user ID {UserId}", assignee, matchedUser.Id);
                return matchedUser.Id.ToString();
            }

            // ユーザーが見つからない場合はエラーをスロー
            _logger.LogError("Could not find user with name '{Assignee}'", assignee);
            throw new ValidationException($"User '{assignee}' not found.");
        }
        catch (ValidationException)
        {
            // ValidationExceptionはそのまま再スロー
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve assignee '{Assignee}'", assignee);
            throw new ValidationException($"Failed to resolve user '{assignee}': {ex.Message}", ex);
        }
    }

    private async Task<string?> ResolveAuthorAsync(string? author, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(author))
            return null;

        if (author == "@me")
        {
            var currentUser = await _redmineService.GetCurrentUserAsync(cancellationToken);
            return currentUser.Id.ToString();
        }

        // 数値の場合はそのままIDとして返す
        if (int.TryParse(author, out _))
        {
            return author;
        }

        // 文字列の場合はユーザー名として扱い、ユーザーIDを検索する
        try
        {
            var users = await _redmineService.GetUsersAsync(null, cancellationToken);
            var matchedUser = users.FirstOrDefault(u =>
                u.DisplayName.Equals(author, StringComparison.OrdinalIgnoreCase) ||
                u.Login?.Equals(author, StringComparison.OrdinalIgnoreCase) == true ||
                (!string.IsNullOrEmpty(u.FirstName) && !string.IsNullOrEmpty(u.LastName) &&
                 ($"{u.FirstName} {u.LastName}".Equals(author, StringComparison.OrdinalIgnoreCase) ||
                  $"{u.LastName} {u.FirstName}".Equals(author, StringComparison.OrdinalIgnoreCase))));

            if (matchedUser != null)
            {
                _logger.LogDebug("Resolved author '{Author}' to user ID {UserId}", author, matchedUser.Id);
                return matchedUser.Id.ToString();
            }

            // ユーザーが見つからない場合はエラーをスロー
            _logger.LogError("Could not find user with name '{Author}'", author);
            throw new ValidationException($"User '{author}' not found.");
        }
        catch (ValidationException)
        {
            // ValidationExceptionはそのまま再スロー
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve author '{Author}'", author);
            throw new ValidationException($"Failed to resolve user '{author}': {ex.Message}", ex);
        }
    }

    private async Task<string?> ResolveStatusAsync(string? status, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(status))
            return null;

        // Handle special keywords
        if (status.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return "*"; // Use * to get all statuses per Redmine API
        }

        if (status.Equals("open", StringComparison.OrdinalIgnoreCase) ||
            status.Equals("closed", StringComparison.OrdinalIgnoreCase))
        {
            return status.ToLower();
        }

        // If numeric, validate it's a valid status ID
        if (int.TryParse(status, out var statusId))
        {
            try
            {
                var statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);
                if (statuses.Any(s => s.Id == statusId))
                {
                    return status;
                }
                else
                {
                    throw new ValidationException($"Status ID '{status}' not found.");
                }
            }
            catch (ValidationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate status ID '{StatusId}'", status);
                throw new ValidationException($"Failed to validate status ID '{status}': {ex.Message}", ex);
            }
        }

        // Try to match by status name
        try
        {
            var statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);
            var matchedStatus = statuses.FirstOrDefault(s =>
                s.Name.Equals(status, StringComparison.OrdinalIgnoreCase));

            if (matchedStatus != null)
            {
                _logger.LogDebug("Resolved status '{Status}' to ID {StatusId}", status, matchedStatus.Id);
                return matchedStatus.Id.ToString();
            }

            // Status not found
            _logger.LogError("Could not find status with name '{Status}'", status);
            throw new ValidationException($"Status '{status}' not found.");
        }
        catch (ValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve status '{Status}'", status);
            throw new ValidationException($"Failed to resolve status '{status}': {ex.Message}", ex);
        }
    }

    private async Task<string?> ResolvePriorityAsync(string? priority, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(priority))
            return null;

        // If numeric, validate it's a valid priority ID
        if (int.TryParse(priority, out var priorityId))
        {
            try
            {
                var priorities = await _redmineService.GetPrioritiesAsync(cancellationToken);
                if (priorities.Any(p => p.Id == priorityId))
                {
                    return priority;
                }
                else
                {
                    throw new ValidationException($"Priority ID '{priority}' not found.");
                }
            }
            catch (ValidationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate priority ID '{PriorityId}'", priority);
                throw new ValidationException($"Failed to validate priority ID '{priority}': {ex.Message}", ex);
            }
        }

        // Try to match by priority name
        try
        {
            var priorities = await _redmineService.GetPrioritiesAsync(cancellationToken);
            var matchedPriority = priorities.FirstOrDefault(p =>
                p.Name.Equals(priority, StringComparison.OrdinalIgnoreCase));

            if (matchedPriority != null)
            {
                _logger.LogDebug("Resolved priority '{Priority}' to ID {PriorityId}", priority, matchedPriority.Id);
                return matchedPriority.Id.ToString();
            }

            // Priority not found
            _logger.LogError("Could not find priority with name '{Priority}'", priority);
            throw new ValidationException($"Priority '{priority}' not found.");
        }
        catch (ValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve priority '{Priority}'", priority);
            throw new ValidationException($"Failed to resolve priority '{priority}': {ex.Message}", ex);
        }
    }

    private async Task<string?> ResolveTargetVersionAsync(string? targetVersion, string? project, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(targetVersion))
            return null;

        if (string.IsNullOrEmpty(project))
        {
            // バージョン ID はプロジェクトによらず一意なので、そのまま絞り込める
            return int.TryParse(targetVersion, out _)
                ? targetVersion
                : throw new ValidationException("--target-version requires --project option when a version name is specified");
        }

        // プロジェクト識別子を解決
        var resolvedProject = await ResolveProjectAsync(project, cancellationToken) ?? project;

        // 数値の場合はバージョンIDとして検証
        if (int.TryParse(targetVersion, out var versionId))
        {
            try
            {
                var versions = await _redmineService.GetVersionsAsync(resolvedProject, cancellationToken);
                if (versions.Any(v => v.Id == versionId))
                {
                    return targetVersion;
                }
                else
                {
                    throw new ValidationException($"Target version ID '{targetVersion}' not found in project '{project}'.");
                }
            }
            catch (ValidationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to validate target version ID '{VersionId}'", targetVersion);
                throw new ValidationException($"Failed to validate target version ID '{targetVersion}': {ex.Message}", ex);
            }
        }

        // バージョン名からIDに変換
        try
        {
            var versions = await _redmineService.GetVersionsAsync(resolvedProject, cancellationToken);
            var matchedVersion = versions.FirstOrDefault(v =>
                v.Name.Equals(targetVersion, StringComparison.OrdinalIgnoreCase));

            if (matchedVersion != null)
            {
                _logger.LogDebug("Resolved target version '{Version}' to ID {VersionId}", targetVersion, matchedVersion.Id);
                return matchedVersion.Id.ToString();
            }

            _logger.LogError("Could not find target version with name '{Version}' in project '{Project}'", targetVersion, project);
            throw new ValidationException($"Target version '{targetVersion}' not found in project '{project}'.");
        }
        catch (ValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve target version '{Version}'", targetVersion);
            throw new ValidationException($"Failed to resolve target version '{targetVersion}': {ex.Message}", ex);
        }
    }

    private async Task<(string? StatusId, IssueStatus? Status)> ResolveStatusForEditAsync(string? status, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(status))
            return (null, null);

        // Handle special keywords - not allowed for editing (exact match only)
        if (status == "all" || status == "open" || status == "closed")
        {
            throw new ValidationException($"Cannot directly set status to '{status}'. Please specify a specific status name or ID.");
        }

        try
        {
            var statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);

            // If numeric, validate it's a valid status ID
            if (int.TryParse(status, out var statusId))
            {
                var matchedStatus = statuses.FirstOrDefault(s => s.Id == statusId);
                if (matchedStatus != null)
                {
                    return (status, matchedStatus);
                }
                else
                {
                    throw new ValidationException($"Status ID '{status}' not found.");
                }
            }

            // Try to match by status name
            var statusByName = statuses.FirstOrDefault(s =>
                s.Name.Equals(status, StringComparison.OrdinalIgnoreCase));

            if (statusByName != null)
            {
                _logger.LogDebug("Resolved status '{Status}' to ID {StatusId}", status, statusByName.Id);
                return (statusByName.Id.ToString(), statusByName);
            }

            // Status not found
            _logger.LogError("Could not find status with name '{Status}'", status);
            throw new ValidationException($"Status '{status}' not found.");
        }
        catch (ValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve status '{Status}'", status);
            throw new ValidationException($"Failed to resolve status '{status}': {ex.Message}", ex);
        }
    }

    private static User? ParseAssignee(string? assignee)
    {
        if (string.IsNullOrEmpty(assignee))
            return null;

        if (int.TryParse(assignee, out var assigneeId))
        {
            return new User { Id = assigneeId };
        }

        return new User { Name = assignee };
    }

    private async Task<string?> ResolveProjectAsync(string? project, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(project))
            return null;

        // 数値の場合はそのままIDとして返す
        if (int.TryParse(project, out _))
        {
            return project;
        }

        // 文字列の場合はプロジェクト名として扱い、プロジェクト識別子を検索する
        try
        {
            var projects = await _redmineService.GetProjectsAsync(cancellationToken);
            var matchedProject = projects.FirstOrDefault(p =>
                p.Name.Equals(project, StringComparison.OrdinalIgnoreCase) ||
                p.Identifier?.Equals(project, StringComparison.OrdinalIgnoreCase) == true);

            if (matchedProject != null)
            {
                _logger.LogDebug("Resolved project '{Project}' to identifier '{Identifier}'", project, matchedProject.Identifier);
                // プロジェクトの場合は識別子を返す（IDではなく）
                return matchedProject.Identifier ?? matchedProject.Id.ToString();
            }

            // プロジェクトが見つからない場合はエラーをスロー
            _logger.LogError("Could not find project with name '{Project}'", project);
            throw new ValidationException($"Project '{project}' not found.");
        }
        catch (ValidationException)
        {
            // ValidationExceptionはそのまま再スロー
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resolve project '{Project}'", project);
            throw new ValidationException($"Failed to resolve project '{project}': {ex.Message}", ex);
        }
    }

    private static Project? ParseProject(string? project)
    {
        if (string.IsNullOrEmpty(project))
            return null;

        if (int.TryParse(project, out var projectId))
        {
            return new Project { Id = projectId };
        }

        return new Project { Identifier = project };
    }

    public async Task<int> EditAsync(
        int issueId,
        string? title,
        string? status,
        string? assignee,
        int? doneRatio,
        string? body,
        string? bodyFile,
        bool web,
        CancellationToken cancellationToken,
        IssueAdditionalFields? additionalFields = null,
        bool json = false)
    {
        try
        {
            _logger.LogDebug("Editing issue {IssueId} - Title: {Title}, Status: {Status}, Assignee: {Assignee}, DoneRatio: {DoneRatio}, Body: {Body}, BodyFile: {BodyFile}, Web: {Web}",
                issueId, title, status, assignee, doneRatio, body != null ? "[provided]" : null, bodyFile, web);

            // Handle --web option
            if (web)
            {
                return await OpenInBrowserAsync(
                    profile => $"{profile.Url.TrimEnd('/')}/issues/{issueId}/edit",
                    "issue edit page",
                    cancellationToken);
            }

            // Validate title
            if (title != null && string.IsNullOrWhiteSpace(title))
            {
                ErrorConsole.Error("Title cannot be empty");
                return 1;
            }

            // Validate done ratio
            if (doneRatio.HasValue && (doneRatio.Value < 0 || doneRatio.Value > 100))
            {
                ErrorConsole.Error("Done ratio must be between 0 and 100");
                return 1;
            }

            // If no options provided, launch interactive mode
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(status) && string.IsNullOrEmpty(assignee) && !doneRatio.HasValue &&
                string.IsNullOrEmpty(body) && string.IsNullOrEmpty(bodyFile) && additionalFields is not { IsEmpty: false })
            {
                if (json)
                {
                    ErrorConsole.Error("No fields to update");
                    return 1;
                }

                return await EditInteractiveAsync(issueId, cancellationToken);
            }

            // Fetch current issue to get the subject
            var currentIssue = await _redmineService.GetIssueAsync(issueId, false, cancellationToken);

            // Track what's being updated for display
            var fieldsToUpdate = new List<string>();
            var updateDetails = new Dictionary<string, string>();

            // Handle title
            if (!string.IsNullOrEmpty(title))
            {
                fieldsToUpdate.Add("title");
                updateDetails["title"] = title;
            }

            // Handle status
            string? statusIdOrName = null;
            if (!string.IsNullOrEmpty(status))
            {
                try
                {
                    var (statusId, statusObj) = await ResolveStatusForEditAsync(status, cancellationToken);
                    if (statusObj != null)
                    {
                        statusIdOrName = status; // Pass the original status string to RedmineService
                        fieldsToUpdate.Add("status");
                        updateDetails["status"] = statusObj.Name;
                    }
                }
                catch (ValidationException ex)
                {
                    ErrorConsole.Error(ex.Message);
                    return 1;
                }
            }

            // Handle assignee
            string? assigneeIdOrUsername = null;
            if (!string.IsNullOrEmpty(assignee))
            {
                assigneeIdOrUsername = assignee; // Let RedmineService handle the resolution
                fieldsToUpdate.Add("assignee");

                if (assignee == "__REMOVE__")
                {
                    updateDetails["assignee"] = "removed";
                }
                else
                {
                    var resolvedAssignee = await ResolveAssigneeAsync(assignee, cancellationToken);
                    updateDetails["assignee"] = resolvedAssignee ?? assignee;
                }
            }

            // Handle done ratio
            if (doneRatio.HasValue)
            {
                fieldsToUpdate.Add("progress");
                updateDetails["progress"] = $"{doneRatio.Value}%";
            }

            // Handle description (body)
            string? description = null;
            if (!string.IsNullOrEmpty(body))
            {
                description = body;
                fieldsToUpdate.Add("description");
                updateDetails["description"] = "updated";
            }
            else if (!string.IsNullOrEmpty(bodyFile))
            {
                try
                {
                    if (bodyFile == "-")
                    {
                        // Read from stdin
                        description = await Console.In.ReadToEndAsync();
                    }
                    else
                    {
                        // Read from file
                        if (!File.Exists(bodyFile))
                        {
                            ErrorConsole.Error($"File not found: {bodyFile}");
                            return 1;
                        }
                        description = await File.ReadAllTextAsync(bodyFile, cancellationToken);
                    }
                    fieldsToUpdate.Add("description");
                    updateDetails["description"] = "updated from file";
                }
                catch (Exception ex)
                {
                    ErrorConsole.Error($"Failed to read body file: {ex.Message}");
                    return 1;
                }
            }

            if (!string.IsNullOrEmpty(additionalFields?.Priority))
            {
                fieldsToUpdate.Add($"priority → {additionalFields.Priority}");
            }

            if (!string.IsNullOrEmpty(additionalFields?.Version))
            {
                fieldsToUpdate.Add($"target version → {additionalFields.Version}");
            }

            if (!string.IsNullOrEmpty(additionalFields?.Notes))
            {
                fieldsToUpdate.Add("comment added");
            }

            // Log what we're updating
            _logger.LogDebug("Updating issue {IssueId} fields: {Fields}", issueId, string.Join(", ", fieldsToUpdate));

            // Update the issue using RedmineService
            var updatedIssue = await _redmineService.UpdateIssueAsync(
                issueId,
                title,
                statusIdOrName,
                assigneeIdOrUsername,
                description,
                doneRatio,
                cancellationToken,
                additionalFields);

            if (json)
            {
                _jsonFormatter.FormatIssueDetails(updatedIssue);
                return 0;
            }

            // Show success message with what was updated
            var updateSummary = TerminalText.Escape(string.Join(", ", fieldsToUpdate.Select(f =>
                f switch
                {
                    "title" => $"title → {updateDetails.GetValueOrDefault("title", "unknown")}",
                    "status" => $"status → {updateDetails.GetValueOrDefault("status", "unknown")}",
                    "assignee" => $"assignee → {updateDetails.GetValueOrDefault("assignee", "unknown")}",
                    "progress" => $"progress → {updateDetails.GetValueOrDefault("progress", "unknown")}",
                    "description" => $"description → {updateDetails.GetValueOrDefault("description", "unknown")}",
                    _ => f
                })));

            var profile = await _configService.GetActiveProfileAsync();
            if (profile != null)
            {
                var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{updatedIssue.Id}";
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} updated ({updateSummary})");
                AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} updated ({updateSummary})");
            }

            return 0;
        }
        catch (ValidationException ex)
        {
            _logger.LogError(ex, "Validation error while editing issue {IssueId}", issueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "API error while editing issue {IssueId}", issueId);

            if (ex.StatusCode == 404)
            {
                ErrorConsole.Error($"Issue #{issueId} not found.");
            }
            else
            {
                ErrorConsole.Error(ex.Message);
            }
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while editing issue {IssueId}", issueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    private async Task<int> EditInteractiveAsync(int issueId, CancellationToken cancellationToken)
    {
        try
        {
            AnsiConsole.MarkupLine($"[bold cyan]Edit Issue #{issueId}[/]");
            AnsiConsole.WriteLine();

            // Fetch current issue details
            var currentIssue = await _redmineService.GetIssueAsync(issueId, false, cancellationToken);

            // Show current values
            AnsiConsole.MarkupLine("[dim]Current values:[/]");
            AnsiConsole.MarkupLine($"  Status: {TerminalText.Escape(currentIssue.Status?.Name ?? "None")}");
            AnsiConsole.MarkupLine($"  Assignee: {TerminalText.Escape(currentIssue.AssignedTo?.DisplayName ?? "None")}");
            AnsiConsole.MarkupLine($"  Progress: {currentIssue.DoneRatio ?? 0}%");
            AnsiConsole.WriteLine();

            // Interactive field selection
            var choices = new List<string> { "Status", "Assignee", "Progress", "Done (save changes)", "Cancel" };
            var updateIssue = new Issue();
            bool hasChanges = false;

            while (true)
            {
                var choice = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("What would you like to edit?")
                        .AddChoices(choices));

                if (choice == "Cancel")
                {
                    AnsiConsole.MarkupLine("[yellow]Edit cancelled[/]");
                    return 0;
                }

                if (choice == "Done (save changes)")
                {
                    if (!hasChanges)
                    {
                        AnsiConsole.MarkupLine("[yellow]No changes to save[/]");
                        return 0;
                    }
                    break;
                }

                switch (choice)
                {
                    case "Status":
                        var statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);
                        var selectedStatus = AnsiConsole.Prompt(
                            new SelectionPrompt<IssueStatus>()
                                .Title("Select new status:")
                                .UseConverter(s => TerminalText.Escape(s.Name))
                                .AddChoices(statuses));
                        updateIssue.Status = selectedStatus;
                        hasChanges = true;
                        AnsiConsole.MarkupLine($"[green]Status will be changed to: {TerminalText.Escape(selectedStatus.Name)}[/]");
                        break;

                    case "Assignee":
                        var assignToMe = AnsiConsole.Confirm("Assign to yourself?", false);
                        if (assignToMe)
                        {
                            var currentUser = await _redmineService.GetCurrentUserAsync(cancellationToken);
                            updateIssue.AssignedTo = currentUser;
                            hasChanges = true;
                            AnsiConsole.MarkupLine($"[green]Will be assigned to: {TerminalText.Escape(currentUser.DisplayName)}[/]");
                        }
                        else
                        {
                            var users = await _redmineService.GetUsersAsync(null, cancellationToken);
                            var selectedUser = AnsiConsole.Prompt(
                                new SelectionPrompt<User>()
                                    .Title("Select assignee:")
                                    .UseConverter(u => TerminalText.Escape(u.DisplayName))
                                    .AddChoices(users));
                            updateIssue.AssignedTo = selectedUser;
                            hasChanges = true;
                            AnsiConsole.MarkupLine($"[green]Will be assigned to: {TerminalText.Escape(selectedUser.DisplayName)}[/]");
                        }
                        break;

                    case "Progress":
                        var newProgress = AnsiConsole.Prompt(
                            new TextPrompt<int>("Enter progress percentage (0-100):")
                                .DefaultValue(currentIssue.DoneRatio ?? 0)
                                .Validate(value =>
                                {
                                    if (value < 0 || value > 100)
                                        return ValidationResult.Error("Progress must be between 0 and 100");
                                    return ValidationResult.Success();
                                }));
                        updateIssue.DoneRatio = newProgress;
                        hasChanges = true;
                        AnsiConsole.MarkupLine($"[green]Progress will be set to: {newProgress}%[/]");
                        break;
                }
            }

            // Update the issue using RedmineService
            // Extract values from updateIssue
            string? statusIdOrName = updateIssue.Status?.Id.ToString();
            string? assigneeIdOrUsername = updateIssue.AssignedTo?.Id.ToString();

            var updatedIssue = await _redmineService.UpdateIssueAsync(
                issueId,
                null, // 件名は対話編集の対象外
                statusIdOrName,
                assigneeIdOrUsername,
                updateIssue.Description,
                updateIssue.DoneRatio,
                cancellationToken);

            // Show success message
            var profile = await _configService.GetActiveProfileAsync();
            if (profile != null)
            {
                var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{updatedIssue.Id}";
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} updated: {TerminalText.Escape(updatedIssue.Subject)}");
                AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} updated: {TerminalText.Escape(updatedIssue.Subject)}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during interactive issue edit");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// コメントを追加し、同時にチケットの属性を更新する（新しいシグネチャ）
    /// </summary>
    public async Task<int> CommentAsync(IssueCommentOptions options, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Processing issue {IssueId} - Message: {HasMessage}, Title: {HasTitle}, Status: {Status}, DoneRatio: {DoneRatio}, Body: {HasBody}, BodyFile: {BodyFile}, Assignee: {Assignee}",
                options.IssueId, !string.IsNullOrEmpty(options.Message), !string.IsNullOrEmpty(options.Title), options.Status, options.DoneRatio, !string.IsNullOrEmpty(options.Description), options.DescriptionFile, options.Assignee);

            // Check if at least one action is provided
            if (string.IsNullOrEmpty(options.Message) && string.IsNullOrEmpty(options.Title) && string.IsNullOrEmpty(options.Status) &&
                !options.DoneRatio.HasValue && string.IsNullOrEmpty(options.Description) && string.IsNullOrEmpty(options.DescriptionFile) && string.IsNullOrEmpty(options.Assignee))
            {
                ErrorConsole.Error("At least one option must be provided");
                return 1;
            }

            // Validate title
            if (options.Title != null && string.IsNullOrWhiteSpace(options.Title))
            {
                ErrorConsole.Error("Title cannot be empty");
                return 1;
            }

            // Validate done ratio
            if (options.DoneRatio.HasValue && (options.DoneRatio.Value < 0 || options.DoneRatio.Value > 100))
            {
                ErrorConsole.Error("Done ratio must be between 0 and 100");
                return 1;
            }

            // Handle description update
            string? description = null;
            if (!string.IsNullOrEmpty(options.Description))
            {
                description = options.Description;
            }
            else if (!string.IsNullOrEmpty(options.DescriptionFile))
            {
                try
                {
                    if (options.DescriptionFile == "-")
                    {
                        // Read from stdin
                        description = await Console.In.ReadToEndAsync();
                    }
                    else
                    {
                        // Read from file
                        if (!File.Exists(options.DescriptionFile))
                        {
                            ErrorConsole.Error($"File not found: {options.DescriptionFile}");
                            return 1;
                        }
                        description = await File.ReadAllTextAsync(options.DescriptionFile, cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    ErrorConsole.Error($"Failed to read body file: {ex.Message}");
                    return 1;
                }
            }

            // Track what we're doing for success message
            var actions = new List<string>();

            // Handle status
            string? statusIdOrName = null;
            if (!string.IsNullOrEmpty(options.Status))
            {
                try
                {
                    var (statusId, statusObj) = await ResolveStatusForEditAsync(options.Status, cancellationToken);
                    if (statusObj != null)
                    {
                        statusIdOrName = options.Status; // Pass the original status string to RedmineService
                        actions.Add($"Status changed to {statusObj.Name}");
                    }
                }
                catch (ValidationException ex)
                {
                    ErrorConsole.Error(ex.Message);
                    return 1;
                }
            }

            // Handle assignee change
            string? assigneeIdOrUsername = null;
            if (!string.IsNullOrEmpty(options.Assignee))
            {
                assigneeIdOrUsername = options.Assignee; // Let RedmineService handle the resolution

                if (options.Assignee == "__REMOVE__")
                {
                    actions.Add("Assignee removed");
                }
                else
                {
                    var resolvedAssignee = await ResolveAssigneeAsync(options.Assignee, cancellationToken);
                    actions.Add($"Assignee changed to {resolvedAssignee ?? options.Assignee}");
                }
            }

            // Track additional field updates
            if (!string.IsNullOrEmpty(options.Title))
            {
                actions.Add($"Title changed");
            }

            if (options.DoneRatio.HasValue)
            {
                actions.Add($"Progress set to {options.DoneRatio.Value}%");
            }

            if (!string.IsNullOrEmpty(description))
            {
                actions.Add("Description updated");
            }

            // Update issue attributes if any are provided
            if (!string.IsNullOrEmpty(options.Title) || !string.IsNullOrEmpty(statusIdOrName) ||
                options.DoneRatio.HasValue || !string.IsNullOrEmpty(description) || !string.IsNullOrEmpty(assigneeIdOrUsername))
            {
                await _redmineService.UpdateIssueAsync(
                    options.IssueId,
                    options.Title,
                    statusIdOrName,
                    assigneeIdOrUsername,
                    description,
                    options.DoneRatio,
                    cancellationToken);
            }

            // Add comment if provided
            if (!string.IsNullOrEmpty(options.Message))
            {
                // Check if the provided message is empty or whitespace
                if (string.IsNullOrWhiteSpace(options.Message))
                {
                    AnsiConsole.MarkupLine("[yellow]Comment cancelled: No text entered[/]");
                    return 1;
                }

                await _redmineService.AddCommentAsync(options.IssueId, options.Message.Trim(), cancellationToken);
                actions.Add("Comment added");
            }

            // Show success message with issue URL
            await ShowSuccessMessageWithUrlAsync(options.IssueId, string.Join(" and ", actions));

            return 0;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "API error while processing issue {IssueId}", options.IssueId);

            if (ex.StatusCode == 404)
            {
                ErrorConsole.Error($"Issue #{options.IssueId} not found.");
            }
            else
            {
                ErrorConsole.Error(ex.Message);
            }
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while processing issue {IssueId}", options.IssueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// コメントを追加し、同時にチケットの属性を更新する（後方互換性のための古いシグネチャ）
    /// </summary>
    public async Task<int> CommentAsync(
        int issueId,
        string? message,
        string? title,
        string? status,
        int? doneRatio,
        string? body,
        string? bodyFile,
        string? assignee,
        CancellationToken cancellationToken)
    {
        var options = new IssueCommentOptions
        {
            IssueId = issueId,
            Message = message,
            Title = title,
            Status = status,
            DoneRatio = doneRatio,
            Description = body,
            DescriptionFile = bodyFile,
            Assignee = assignee
        };

        return await CommentAsync(options, cancellationToken);
    }

    // Overload for backward compatibility (for existing tests with minimum parameters)
    public async Task<int> CommentAsync(int issueId, string? message, CancellationToken cancellationToken)
    {
        // If message is null, this will handle the editor opening scenario
        if (message == null)
        {
            var commentText = await OpenEditorForCommentAsync();
            if (string.IsNullOrWhiteSpace(commentText))
            {
                AnsiConsole.MarkupLine("[yellow]Comment cancelled: No text entered[/]");
                return 1;
            }
            message = commentText;
        }

        var options = new IssueCommentOptions
        {
            IssueId = issueId,
            Message = message
        };

        return await CommentAsync(options, cancellationToken);
    }

    private async Task<string> OpenEditorForCommentAsync()
    {
        var tempFilePath = Path.GetTempFileName();
        try
        {
            var editor = GetDefaultEditor();
            await WriteCommentTemplateAsync(tempFilePath);
            await LaunchEditorAsync(editor, tempFilePath);
            var content = await ReadAndParseCommentAsync(tempFilePath);
            return content;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open editor, falling back to console input");
            return await GetCommentFromConsoleAsync();
        }
        finally
        {
            DeleteTempFile(tempFilePath);
        }
    }

    private static string GetDefaultEditor()
    {
        var editor = Environment.GetEnvironmentVariable("EDITOR");
        if (!string.IsNullOrEmpty(editor))
        {
            return editor;
        }

        // Default editors based on platform
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "notepad" : "nano";
    }

    private static async Task WriteCommentTemplateAsync(string filePath)
    {
        const string template = "# Enter your comment above this line\n# Lines starting with # are ignored\n";
        await File.WriteAllTextAsync(filePath, template);
    }

    private static async Task LaunchEditorAsync(string editor, string filePath)
    {
        var processInfo = new ProcessStartInfo
        {
            FileName = editor,
            Arguments = filePath,
            UseShellExecute = false
        };

        var process = Process.Start(processInfo);
        if (process != null)
        {
            await process.WaitForExitAsync();
        }
    }

    private static async Task<string> ReadAndParseCommentAsync(string filePath)
    {
        var content = await File.ReadAllTextAsync(filePath);

        // Remove comment lines and instruction lines
        var lines = content.Split('\n')
            .Where(line => !line.TrimStart().StartsWith("#"))
            .Select(line => line.TrimEnd('\r', '\n'));

        return string.Join('\n', lines).Trim();
    }

    private static async Task<string> GetCommentFromConsoleAsync()
    {
        AnsiConsole.MarkupLine("[yellow]Could not open editor. Please enter comment text:[/]");
        var input = AnsiConsole.Prompt(
            new TextPrompt<string>("Comment:")
                .AllowEmpty());
        return await Task.FromResult(input);
    }

    private static void DeleteTempFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private async Task ShowSuccessMessageWithUrlAsync(int issueId, string action)
    {
        var profile = await _configService.GetActiveProfileAsync();
        if (profile != null)
        {
            var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{issueId}";
            AnsiConsole.MarkupLine($"[green]✓[/] {TerminalText.Escape(action)} to issue #{issueId}");
            AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
        }
        else
        {
            AnsiConsole.MarkupLine($"[green]✓[/] {TerminalText.Escape(action)} to issue #{issueId}");
        }
    }

    public async Task<int> ListAttachmentsAsync(int issueId, bool json, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Listing attachments for issue {IssueId}", issueId);

            var issue = await _redmineService.GetIssueAsync(issueId, false, cancellationToken);

            if (json)
            {
                _jsonFormatter.FormatAttachments(issue.Attachments ?? []);
            }
            else if (issue.Attachments == null || issue.Attachments.Count == 0)
            {
                AnsiConsole.MarkupLine($"[yellow]No attachments found for issue #{issueId}[/]");
            }
            else
            {
                _tableFormatter.FormatAttachments(issue.Attachments);
            }

            return 0;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "Failed to list attachments for issue {IssueId}", issueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error listing attachments for issue {IssueId}", issueId);
            ErrorConsole.Error("An unexpected error occurred");
            return 1;
        }
    }

    public async Task<int> DownloadAttachmentsAsync(int issueId, bool all, string? outputDirectory, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Downloading attachments for issue {IssueId}", issueId);

            var issue = await _redmineService.GetIssueAsync(issueId, false, cancellationToken);

            if (issue.Attachments == null || issue.Attachments.Count == 0)
            {
                AnsiConsole.MarkupLine($"[yellow]No attachments found for issue #{issueId}[/]");
                return 0;
            }

            List<Attachment> attachmentsToDownload;

            if (all)
            {
                attachmentsToDownload = issue.Attachments;
            }
            else
            {
                // Interactive selection using MultiSelectionPrompt
                attachmentsToDownload = AnsiConsole.Prompt(
                    new MultiSelectionPrompt<Attachment>()
                        .Title("Select attachments to download:")
                        .NotRequired()
                        .UseConverter(a => TerminalText.Escape($"{a.Filename} ({FormatFileSize(a.Filesize)})"))
                        .AddChoices(issue.Attachments));

                if (attachmentsToDownload.Count == 0)
                {
                    AnsiConsole.MarkupLine("[yellow]No attachments selected[/]");
                    return 0;
                }
            }

            // Set output directory
            outputDirectory ??= Directory.GetCurrentDirectory();
            if (!Directory.Exists(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            var downloadedCount = 0;
            var errors = new List<string>();
            var errorLock = new object();

            // Track used filenames to avoid conflicts
            var usedFilenames = new HashSet<string>();
            var filenameLock = new object();

            // Download attachments with progress
            await AnsiConsole.Progress()
                .Columns(new ProgressColumn[]
                {
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new SpinnerColumn()
                })
                .StartAsync(async ctx =>
                {
                    var downloadTasks = new List<Task>();

                    foreach (var attachment in attachmentsToDownload)
                    {
                        var safeFilename = SafeFilename.From(attachment.Filename);
                        var task = ctx.AddTask($"[green]Downloading {Markup.Escape(safeFilename)}[/]");

                        downloadTasks.Add(Task.Run(async () =>
                        {
                            try
                            {
                                using var stream = await _redmineService.DownloadAttachmentAsync(attachment.Id, cancellationToken);

                                string fileName;
                                string filePath;
                                FileStream? fileStream = null;

                                // Generate unique filename and create file (thread-safe)
                                lock (filenameLock)
                                {
                                    fileName = safeFilename;
                                    filePath = Path.Combine(outputDirectory, fileName);

                                    var counter = 1;
                                    while (File.Exists(filePath) || usedFilenames.Contains(filePath))
                                    {
                                        var fileNameWithoutExt = Path.GetFileNameWithoutExtension(safeFilename);
                                        var extension = Path.GetExtension(safeFilename);
                                        fileName = $"{fileNameWithoutExt}_{counter}{extension}";
                                        filePath = Path.Combine(outputDirectory, fileName);
                                        counter++;
                                    }

                                    usedFilenames.Add(filePath);
                                    // Create file inside the lock to avoid race conditions
                                    fileStream = File.Create(filePath);
                                }

                                try
                                {
                                    using (fileStream)
                                    {
                                        await stream.CopyToAsync(fileStream);
                                    }
                                }
                                catch
                                {
                                    // Clean up on error
                                    lock (filenameLock)
                                    {
                                        usedFilenames.Remove(filePath);
                                    }
                                    throw;
                                }

                                task.Increment(100);
                                Interlocked.Increment(ref downloadedCount);

                                AnsiConsole.MarkupLine($"[green]✓[/] Downloaded {TerminalText.Escape(attachment.Filename)} as {TerminalText.Escape(fileName)}");
                            }
                            catch (Exception ex)
                            {
                                task.StopTask();
                                lock (errorLock)
                                {
                                    errors.Add($"{attachment.Filename}: {ex.Message}");
                                }
                                _logger.LogError(ex, "Failed to download attachment {AttachmentId}", attachment.Id);
                            }
                        }));
                    }

                    await Task.WhenAll(downloadTasks);
                });

            if (downloadedCount > 0)
            {
                AnsiConsole.MarkupLine($"[green]Downloaded {downloadedCount} attachment{(downloadedCount > 1 ? "s" : "")}[/]");
            }

            if (errors.Count > 0)
            {
                foreach (var error in errors)
                {
                    ErrorConsole.Error($"Failed to download {error}");
                }
                return 1;
            }

            return 0;
        }
        catch (RedmineApiException ex)
        {
            _logger.LogError(ex, "Failed to download attachments for issue {IssueId}", issueId);
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error downloading attachments for issue {IssueId}", issueId);
            ErrorConsole.Error("An unexpected error occurred");
            return 1;
        }
    }

    private static string FormatFileSize(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }
        return $"{len:0.#} {sizes[order]}";
    }

    private static bool IsValidSortParameter(string sort)
    {
        var validFields = new HashSet<string>
        {
            "id", "subject", "status", "priority", "author", "assigned_to",
            "updated_on", "created_on", "start_date", "due_date", "done_ratio",
            "category", "fixed_version"
        };

        // Split by comma for multiple sort fields
        var sortFields = sort.Split(',');

        foreach (var sortField in sortFields)
        {
            // Split by colon to get field and direction
            var parts = sortField.Trim().Split(':');

            if (parts.Length == 0 || parts.Length > 2)
                return false;

            var field = parts[0].Trim();

            // Check if field is valid
            if (!validFields.Contains(field))
                return false;

            // If direction is specified, check if it's valid
            if (parts.Length == 2)
            {
                var direction = parts[1].Trim().ToLower();
                if (direction != "asc" && direction != "desc")
                    return false;
            }
        }

        return true;
    }

    public async Task<int> CloseAsync(
        int[] issueIds,
        string? message,
        string? status,
        int? doneRatio,
        bool json,
        CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Closing issues {IssueIds} - Message: {HasMessage}, Status: {Status}, DoneRatio: {DoneRatio}",
                issueIds, !string.IsNullOrEmpty(message), status, doneRatio);

            if (issueIds.Length == 0)
            {
                ErrorConsole.Error("No issue IDs specified");
                return 1;
            }

            // If no done ratio specified, default to 100
            doneRatio ??= 100;

            // Validate done ratio
            if (doneRatio < 0 || doneRatio > 100)
            {
                ErrorConsole.Error("Done ratio must be between 0 and 100");
                return 1;
            }

            var closedIssues = new List<Issue>();
            var errors = new List<string>();

            // Get available statuses to find default close status if needed
            List<IssueStatus>? statuses = null;
            string? closeStatusId = status;

            if (string.IsNullOrEmpty(status))
            {
                // Get statuses and find the first closed status
                statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);
                var defaultCloseStatus = statuses.FirstOrDefault(s => s.IsClosed == true);

                if (defaultCloseStatus == null)
                {
                    ErrorConsole.Error("No closed status found in the system");
                    return 1;
                }

                closeStatusId = defaultCloseStatus.Id.ToString();
                _logger.LogDebug("Using default close status: {StatusName} (ID: {StatusId})", defaultCloseStatus.Name, defaultCloseStatus.Id);
            }
            else
            {
                // Validate the specified status
                statuses = await _redmineService.GetIssueStatusesAsync(cancellationToken);
                var (resolvedStatusId, resolvedStatus) = await ResolveStatusForEditAsync(status, cancellationToken);

                if (resolvedStatus != null && resolvedStatus.IsClosed != true)
                {
                    ErrorConsole.Warning($"Status '{resolvedStatus.Name}' is not a closed status, but proceeding anyway");
                }

                closeStatusId = resolvedStatusId;
            }

            // Process each issue
            foreach (var issueId in issueIds)
            {
                try
                {
                    // Get current issue to check if already closed
                    var currentIssue = await _redmineService.GetIssueAsync(issueId, false, cancellationToken);

                    // Check if already closed
                    if (currentIssue.Status?.IsClosed == true)
                    {
                        ErrorConsole.Warning($"Issue #{issueId} is already closed (status: {currentIssue.Status.Name})");
                        closedIssues.Add(currentIssue);
                        continue;
                    }

                    // 終了とコメントを 1 回の更新で送る。分けると、片方だけが反映された状態が残りうる。
                    var updatedIssue = await _redmineService.UpdateIssueAsync(
                        issueId,
                        null, // keep existing subject
                        closeStatusId,
                        null, // keep existing assignee
                        null, // keep existing description
                        doneRatio,
                        cancellationToken,
                        string.IsNullOrEmpty(message) ? null : new IssueAdditionalFields(Notes: message));

                    closedIssues.Add(updatedIssue);

                    if (!json)
                    {
                        var profile = await _configService.GetActiveProfileAsync();
                        if (profile != null)
                        {
                            var issueUrl = $"{profile.Url.TrimEnd('/')}/issues/{updatedIssue.Id}";
                            AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} closed: {TerminalText.Escape(updatedIssue.Subject)}");
                            AnsiConsole.MarkupLine($"[dim]View at: {TerminalText.Escape(issueUrl)}[/]");
                        }
                        else
                        {
                            AnsiConsole.MarkupLine($"[green]✓[/] Issue #{updatedIssue.Id} closed: {TerminalText.Escape(updatedIssue.Subject)}");
                        }
                    }
                }
                catch (RedmineApiException ex) when (ex.StatusCode == 404)
                {
                    errors.Add($"Issue #{issueId}: Not found");
                    _logger.LogError(ex, "Issue {IssueId} not found", issueId);
                }
                catch (Exception ex)
                {
                    errors.Add(SecretRedactor.Redact($"Issue #{issueId}: {ex.Message}"));
                    _logger.LogError(ex, "Failed to close issue {IssueId}", issueId);
                }
            }

            // Output results
            if (json)
            {
                _jsonFormatter.FormatCloseResult(new IssueCloseResult
                {
                    Closed = closedIssues
                        .Select(i => new IssueCloseResult.ClosedIssue(i.Id, i.Subject, i.Status?.Name, i.DoneRatio))
                        .ToList(),
                    Errors = errors.Select(e => new IssueCloseResult.CloseError(e)).ToList()
                });
            }
            else if (errors.Count > 0)
            {
                foreach (var error in errors)
                {
                    ErrorConsole.Error($"Failed to close {error}");
                }
            }

            // Return non-zero if any errors occurred
            return errors.Count > 0 ? 1 : 0;
        }
        catch (ValidationException ex)
        {
            _logger.LogError(ex, "Validation error while closing issues");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while closing issues");
            ErrorConsole.Error(ex.Message);
            return 1;
        }
    }
}
