using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using Microsoft.Extensions.Logging;

using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Models;
using RedmineCLI.Services;
using RedmineCLI.Utils;

namespace RedmineCLI.ApiClient;

public class RedmineApiClient : IRedmineApiClient
{
    private readonly HttpClient _httpClient;
    private readonly IConfigService _configService;
    private readonly ILogger<RedmineApiClient> _logger;
    private readonly ICredentialService _credentialService;
    private RedmineConnection? _connection;

    public RedmineApiClient(
        HttpClient httpClient,
        IConfigService configService,
        ICredentialService credentialService,
        ILogger<RedmineApiClient> logger)
    {
        _httpClient = httpClient;
        _configService = configService;
        _credentialService = credentialService;
        _logger = logger;
    }

    public async Task<IssuesResponse> GetIssuesAsync(
        int? assignedToId = null,
        int? projectId = null,
        string? status = null,
        int? limit = null,
        int? offset = null,
        CancellationToken cancellationToken = default)
    {
        var queryString = BuildQueryString(new Dictionary<string, string?>
        {
            ["assigned_to_id"] = assignedToId?.ToString(),
            ["project_id"] = projectId?.ToString(),
            ["status_id"] = status,
            ["limit"] = limit?.ToString(),
            ["offset"] = offset?.ToString()
        });

        var path = $"issues.json{queryString}";
        return await GetAsync(path, RedmineJsonContext.Default.IssuesResponse, "issues", cancellationToken)
               ?? new IssuesResponse();
    }

    public async Task<Issue> GetIssueAsync(int id, CancellationToken cancellationToken = default)
    {
        var path = $"issues/{id}.json?include=attachments";
        var issueResponse = await GetAsync(path, RedmineJsonContext.Default.IssueResponse, $"get issue {id}", cancellationToken);

        return issueResponse?.Issue ?? throw new RedmineApiException(
            (int)HttpStatusCode.NotFound,
            $"Issue with ID {id} not found");
    }

    public async Task<Issue> GetIssueAsync(int id, bool includeJournals, CancellationToken cancellationToken = default)
    {
        var path = includeJournals
            ? $"issues/{id}.json?include=journals,attachments"
            : $"issues/{id}.json?include=attachments";

        var issueResponse = await GetAsync(path, RedmineJsonContext.Default.IssueResponse, $"get issue {id}", cancellationToken);

        return issueResponse?.Issue ?? throw new RedmineApiException(
            (int)HttpStatusCode.NotFound,
            $"Issue with ID {id} not found");
    }

    public async Task<Issue> CreateIssueAsync(Issue issue, CancellationToken cancellationToken = default)
    {
        var path = "issues.json";

        // Convert Issue to IssueCreateData for proper API format
        var createData = new IssueCreateData
        {
            Subject = issue.Subject,
            Description = issue.Description,
            ProjectId = issue.Project?.Id,
            AssignedToId = issue.AssignedTo?.Id,
            PriorityId = issue.Priority?.Id,
            StatusId = issue.Status?.Id,
            TrackerId = issue.Tracker?.Id,
            FixedVersionId = issue.FixedVersion?.Id
        };

        var requestBody = new IssueCreateRequest { Issue = createData };
        var issueResponse = await PostAsync(path, requestBody, RedmineJsonContext.Default.IssueCreateRequest, RedmineJsonContext.Default.IssueResponse, "create issue", cancellationToken);

        return issueResponse?.Issue ?? throw new RedmineApiException(
            (int)HttpStatusCode.InternalServerError,
            "Failed to create issue");
    }

    public async Task<Issue> UpdateIssueAsync(int id, Issue issue, CancellationToken cancellationToken = default, string? notes = null)
    {
        var path = $"issues/{id}.json";

        // Convert Issue to IssueUpdateData for partial updates
        var updateData = new IssueUpdateData
        {
            FixedVersionId = issue.FixedVersion?.Id,
            Notes = notes
        };

        // Only set fields that are not null in the input Issue
        if (issue.Subject != null)
            updateData.Subject = issue.Subject;

        if (issue.Description != null)
            updateData.Description = issue.Description;

        if (issue.Status != null)
        {
            // Use the ID if available, otherwise try to parse the name as an ID
            if (issue.Status.Id > 0)
            {
                updateData.StatusId = issue.Status.Id;
            }
            else if (int.TryParse(issue.Status.Name, out var statusId))
            {
                updateData.StatusId = statusId;
            }
            else
            {
                // TODO: In a real implementation, we would need to look up the status ID by name
                // For now, we'll let the API handle the validation
                throw new ValidationException($"Status '{issue.Status.Name}' needs to be resolved to an ID");
            }
        }

        if (issue.AssignedTo != null)
        {
            // Special handling for removing assignee
            if (issue.AssignedTo.Id == -1)
            {
                // We'll handle this case separately with dynamic JSON
                // For now, don't set AssignedToId
            }
            else
            {
                updateData.AssignedToId = issue.AssignedTo.Id;
            }
        }

        if (issue.DoneRatio.HasValue)
        {
            updateData.DoneRatio = issue.DoneRatio.Value;
        }

        if (issue.Priority != null && issue.Priority.Id > 0)
        {
            updateData.PriorityId = issue.Priority.Id;
        }

        // Check if we need to handle special assignee removal case
        if (issue.AssignedTo != null && issue.AssignedTo.Id == -1)
        {
            // Build JSON manually for assignee removal case
            var json = System.Text.Json.JsonSerializer.Serialize(updateData, RedmineJsonContext.Default.IssueUpdateData);
            var jsonObj = System.Text.Json.JsonDocument.Parse(json);

            using var stream = new MemoryStream();
            using var writer = new System.Text.Json.Utf8JsonWriter(stream);

            writer.WriteStartObject();
            writer.WriteStartObject("issue");

            // Copy all existing properties
            foreach (var prop in jsonObj.RootElement.EnumerateObject())
            {
                prop.WriteTo(writer);
            }

            // Add assigned_to_id with empty string
            writer.WriteString("assigned_to_id", "");

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.Flush();

            var jsonString = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            var content = new StringContent(jsonString, System.Text.Encoding.UTF8, "application/json");

            var connection = await ConnectAsync();
            using var response = await connection.SendAsync(HttpMethod.Put, path, content, RedirectPolicy.Reject, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);

            // Redmine might return empty response for successful updates
            var responseContent = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(responseContent))
            {
                return await GetIssueAsync(id, false, cancellationToken);
            }

            var issueResponse = System.Text.Json.JsonSerializer.Deserialize(responseContent, RedmineJsonContext.Default.IssueResponse);
            return issueResponse?.Issue ?? await GetIssueAsync(id, false, cancellationToken);
        }
        else
        {
            var requestBody = new IssueUpdateRequest { Issue = updateData };
            var issueResponse = await PutAsync(path, requestBody, RedmineJsonContext.Default.IssueUpdateRequest, RedmineJsonContext.Default.IssueResponse, $"update issue {id}", cancellationToken);

            // If the response is empty (which is valid for Redmine), fetch the updated issue
            if (issueResponse?.Issue == null)
            {
                return await GetIssueAsync(id, false, cancellationToken);
            }

            return issueResponse.Issue;
        }
    }

    public async Task AddCommentAsync(int issueId, string comment, CancellationToken cancellationToken = default)
    {
        var path = $"issues/{issueId}.json";
        var requestBody = new CommentRequest
        {
            Issue = new CommentData { Notes = comment }
        };

        await PutAsyncVoid(path, requestBody, RedmineJsonContext.Default.CommentRequest, $"add comment to issue {issueId}", cancellationToken);
    }

    public async Task<List<Project>> GetProjectsAsync(CancellationToken cancellationToken = default)
    {
        var projects = new List<Project>();
        ProjectsResponse? page;
        do
        {
            // 100 は Redmine が 1 回に返す件数の上限。サーバーの上限がこれより小さい場合に備え、受け取った件数だけ進める。
            page = await GetAsync($"projects.json?limit=100&offset={projects.Count}", RedmineJsonContext.Default.ProjectsResponse, "projects", cancellationToken);
            projects.AddRange(page?.Projects ?? []);
        }
        while (page is { Projects.Count: > 0 } && projects.Count < page.TotalCount);

        return projects;
    }

    public async Task<List<User>> GetUsersAsync(int? limit = null, CancellationToken cancellationToken = default)
    {
        var queryParams = new Dictionary<string, string?>();
        if (limit.HasValue)
        {
            queryParams["limit"] = limit.Value.ToString();
        }
        else
        {
            queryParams["limit"] = "30"; // Default limit
        }

        var queryString = BuildQueryString(queryParams);
        var path = $"users.json{queryString}";
        var usersResponse = await GetAsync(path, RedmineJsonContext.Default.UsersResponse, "users", cancellationToken);
        return usersResponse?.Users ?? new List<User>();
    }

    public async Task<List<IssueStatus>> GetIssueStatusesAsync(CancellationToken cancellationToken = default)
    {
        var path = "issue_statuses.json";
        var statusesResponse = await GetAsync(path, RedmineJsonContext.Default.IssueStatusesResponse, "issue statuses", cancellationToken);
        return statusesResponse?.IssueStatuses ?? new List<IssueStatus>();
    }

    public async Task<List<Priority>> GetPrioritiesAsync(CancellationToken cancellationToken = default)
    {
        var path = "enumerations/issue_priorities.json";
        var prioritiesResponse = await GetAsync(path, RedmineJsonContext.Default.PrioritiesResponse, "issue priorities", cancellationToken);
        return prioritiesResponse?.Priorities ?? new List<Priority>();
    }

    public async Task<List<TargetVersion>> GetVersionsAsync(string projectId, CancellationToken cancellationToken = default)
    {
        var path = $"projects/{Uri.EscapeDataString(projectId)}/versions.json";
        var versionsResponse = await GetAsync(path, RedmineJsonContext.Default.VersionsResponse, "versions", cancellationToken);
        return versionsResponse?.Versions ?? new List<TargetVersion>();
    }

    public async Task<List<Issue>> GetIssuesAsync(IssueFilter filter, CancellationToken cancellationToken = default)
    {
        var queryString = BuildQueryString(new Dictionary<string, string?>
        {
            ["assigned_to_id"] = filter.AssignedToId,
            ["project_id"] = filter.ProjectId,
            ["status_id"] = filter.StatusId,
            ["priority_id"] = filter.PriorityId,
            ["author_id"] = filter.AuthorId,
            ["fixed_version_id"] = filter.FixedVersionId,
            ["limit"] = filter.Limit?.ToString(),
            ["offset"] = filter.Offset?.ToString(),
            ["sort"] = filter.Sort
        });

        var path = $"issues.json{queryString}";
        var response = await GetAsync(path, RedmineJsonContext.Default.IssuesResponse, "issues", cancellationToken);
        return response?.Issues ?? new List<Issue>();
    }

    public async Task<User> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var path = "users/current.json";
        var response = await GetAsync(path, RedmineJsonContext.Default.UserResponse, "current user", cancellationToken);
        return response?.User ?? throw new InvalidOperationException("Failed to get current user");
    }

    public async Task<User> GetCurrentUserAsync(string url, string apiKey, CancellationToken cancellationToken = default)
    {
        using var httpClient = new HttpClient(RedmineConnection.CreateHandler());
        var connection = new RedmineConnection(httpClient, url, apiKey);

        using var response = await connection.SendAsync(HttpMethod.Get, "users/current.json", null, RedirectPolicy.Reject, cancellationToken);
        await EnsureSuccessStatusCodeAsync(response);

        try
        {
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize(json, RedmineJsonContext.Default.UserResponse)?.User
                   ?? throw new InvalidOperationException("The server did not return the current user.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The server did not return a Redmine API response. Please check the URL.", ex);
        }
    }

    public async Task<List<Tracker>> GetTrackersAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetAsync("trackers.json", RedmineJsonContext.Default.TrackersResponse, "trackers", cancellationToken);
        return response?.Trackers ?? new List<Tracker>();
    }

    public async Task<List<Issue>> SearchIssuesAsync(
        string searchQuery,
        string? assignedToId = null,
        string? statusId = null,
        string? projectId = null,
        int? limit = null,
        int? offset = null,
        string? sort = null,
        CancellationToken cancellationToken = default)
    {
        var queryParams = new Dictionary<string, string?>
        {
            ["q"] = searchQuery,
            ["issues"] = "1", // Search in issues
            ["limit"] = limit?.ToString(),
            ["offset"] = offset?.ToString()
        };

        // Add filters if specified
        if (!string.IsNullOrEmpty(assignedToId))
        {
            queryParams["assigned_to_id"] = assignedToId;
        }

        if (!string.IsNullOrEmpty(statusId))
        {
            if (statusId == "open")
            {
                queryParams["open_issues"] = "1";
            }
            else if (statusId == "closed")
            {
                queryParams["open_issues"] = "0";
            }
            else
            {
                queryParams["status_id"] = statusId;
            }
        }

        if (!string.IsNullOrEmpty(projectId))
        {
            queryParams["project_id"] = projectId;
        }

        if (!string.IsNullOrEmpty(sort))
        {
            queryParams["sort"] = sort;
        }

        var queryString = BuildQueryString(queryParams);
        var path = $"search.json{queryString}";

        var response = await GetAsync(path, RedmineJsonContext.Default.SearchResponse, "search", cancellationToken);

        // Extract issues from search results
        var issues = new List<Issue>();
        if (response?.Results != null)
        {
            foreach (var result in response.Results)
            {
                // Include all issue types (issue, issue-closed, etc.)
                if (result.Type != null && result.Type.StartsWith("issue") && result.Id.HasValue)
                {
                    issues.Add(new Issue
                    {
                        Id = result.Id.Value,
                        Subject = result.Title ?? string.Empty,
                        Description = result.Description,
                        CreatedOn = result.Datetime ?? DateTime.UtcNow,
                        UpdatedOn = result.Datetime ?? DateTime.UtcNow,
                        SearchResultType = result.Type
                    });
                }
            }
        }

        return issues;
    }

    private async Task<RedmineConnection> ConnectAsync()
    {
        // キーリングの参照は外部プロセスを起動しうるため、1 回だけ行う
        if (_connection != null)
            return _connection;

        var profile = await _configService.GetActiveProfileAsync();
        if (profile == null || string.IsNullOrEmpty(profile.Url))
        {
            throw new InvalidOperationException("No active profile found. Please run 'redmine auth login' first.");
        }

        var apiKey = _credentialService.Resolve(profile)
            ?? throw new InvalidOperationException(
                $"No API key found for profile '{profile.Name}'. Please run 'redmine auth login' or set {CredentialService.EnvironmentVariable}.");

        return _connection = new RedmineConnection(_httpClient, profile.Url, apiKey.Value);
    }

    private static async Task EnsureSuccessStatusCodeAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var content = await response.Content.ReadAsStringAsync();
        var statusCode = (int)response.StatusCode;
        var reasonPhrase = response.ReasonPhrase ?? response.StatusCode.ToString();

        string errorMessage;
        try
        {
            var errorResponse = JsonSerializer.Deserialize(content, RedmineJsonContext.Default.ErrorResponse);
            errorMessage = errorResponse?.Errors?.FirstOrDefault() ?? reasonPhrase;
        }
        catch
        {
            errorMessage = string.IsNullOrEmpty(content) ? reasonPhrase : content;
        }

        // サーバーが受け取った API キーを応答に含めても、メッセージに残さない
        throw new RedmineApiException(
            statusCode, SecretRedactor.Redact($"{reasonPhrase}: {errorMessage}"), SecretRedactor.Redact(content));
    }

    private static string BuildQueryString(Dictionary<string, string?> parameters)
    {
        var validParams = parameters
            .Where(kvp => !string.IsNullOrEmpty(kvp.Value))
            .Select(kvp => $"{kvp.Key}={Uri.EscapeDataString(kvp.Value!)}")
            .ToList();

        return validParams.Count > 0 ? "?" + string.Join("&", validParams) : string.Empty;
    }

    private async Task<T?> GetAsync<T>(string path, JsonTypeInfo<T> typeInfo, string operationName, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync();
        _logger.LogDebug("Performing GET request for {Operation}: {Path}", operationName, path);

        try
        {
            using var response = await connection.SendAsync(HttpMethod.Get, path, null, RedirectPolicy.SameOrigin, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);

            var jsonContent = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize(jsonContent, typeInfo);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while performing {Operation}", operationName);
            throw;
        }
    }

    private async Task<TResponse?> PostAsync<TRequest, TResponse>(string path, TRequest requestBody, JsonTypeInfo<TRequest> requestTypeInfo, JsonTypeInfo<TResponse> responseTypeInfo, string operationName, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync();
        _logger.LogDebug("Performing POST request for {Operation}: {Path}", operationName, path);

        try
        {
            var json = JsonSerializer.Serialize(requestBody, requestTypeInfo);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await connection.SendAsync(HttpMethod.Post, path, content, RedirectPolicy.Reject, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);

            var jsonContent = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonSerializer.Deserialize(jsonContent, responseTypeInfo);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while performing {Operation}", operationName);
            throw;
        }
    }

    private async Task<TResponse?> PutAsync<TRequest, TResponse>(string path, TRequest requestBody, JsonTypeInfo<TRequest> requestTypeInfo, JsonTypeInfo<TResponse> responseTypeInfo, string operationName, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync();
        _logger.LogDebug("Performing PUT request for {Operation}: {Path}", operationName, path);

        try
        {
            var json = JsonSerializer.Serialize(requestBody, requestTypeInfo);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await connection.SendAsync(HttpMethod.Put, path, content, RedirectPolicy.Reject, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);

            var jsonContent = await response.Content.ReadAsStringAsync(cancellationToken);

            // Handle empty responses (204 No Content or empty 200 OK)
            if (string.IsNullOrWhiteSpace(jsonContent))
            {
                return default(TResponse);
            }

            return JsonSerializer.Deserialize(jsonContent, responseTypeInfo);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while performing {Operation}", operationName);
            throw;
        }
    }

    private async Task PutAsyncVoid<TRequest>(string path, TRequest requestBody, JsonTypeInfo<TRequest> requestTypeInfo, string operationName, CancellationToken cancellationToken)
    {
        var connection = await ConnectAsync();
        _logger.LogDebug("Performing PUT request for {Operation}: {Path}", operationName, path);

        try
        {
            var json = JsonSerializer.Serialize(requestBody, requestTypeInfo);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await connection.SendAsync(HttpMethod.Put, path, content, RedirectPolicy.Reject, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while performing {Operation}", operationName);
            throw;
        }
    }

    public async Task<Attachment> GetAttachmentAsync(int id, CancellationToken cancellationToken = default)
    {
        var path = $"attachments/{id}.json";
        var attachmentResponse = await GetAsync(path, RedmineJsonContext.Default.AttachmentResponse, $"get attachment {id}", cancellationToken);

        return attachmentResponse?.Attachment ?? throw new RedmineApiException(
            (int)HttpStatusCode.NotFound,
            $"Attachment with ID {id} not found");
    }

    public async Task<Stream> DownloadAttachmentAsync(int id, CancellationToken cancellationToken = default)
    {
        var url = $"attachments/download/{id}";
        return await DownloadAttachmentAsync(url, cancellationToken);
    }

    public async Task<Stream> DownloadAttachmentAsync(string contentUrl, CancellationToken cancellationToken = default)
    {
        var connection = await ConnectAsync();
        _logger.LogDebug("Downloading attachment from: {Url}", contentUrl);

        try
        {
            // 相対 URL は、サブパスを含む接続先 URL を基準に解決する
            if (!contentUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !contentUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                contentUrl = contentUrl.TrimStart('/');
            }

            var response = await connection.SendAsync(HttpMethod.Get, contentUrl, null, RedirectPolicy.AnyOrigin, cancellationToken);
            await EnsureSuccessStatusCodeAsync(response);

            return await response.Content.ReadAsStreamAsync(cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while downloading attachment");
            throw;
        }
    }

}
