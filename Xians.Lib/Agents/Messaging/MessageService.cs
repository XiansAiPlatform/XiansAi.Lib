using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Xians.Lib.Common;
using Xians.Lib.Common.Exceptions;
using Xians.Lib.Temporal.Workflows.Messaging.Models;
using Xians.Lib.Common.Infrastructure;
using Xians.Lib.Common.Models;
using Xians.Lib.Agents.Core;

namespace Xians.Lib.Agents.Messaging;

/// <summary>
/// Core service for message operations.
/// Shared by both MessageActivities and ActivityUserMessageContext to avoid code duplication.
/// </summary>
internal class MessageService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly FileSendService _fileSendService;

    public MessageService(HttpClient httpClient, ILogger logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // A single instance is shared by concurrent activity executions, so this cannot be a
        // lazily assigned field.
        _fileSendService = new FileSendService(_httpClient, _logger, this);
    }

    /// <summary>
    /// Retrieves paginated chat history for a conversation from the server.
    /// </summary>
    /// <param name="request">The get message history request containing workflow type, participant ID, scope, tenant ID, page, and page size.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A list of messages for the requested page.</returns>
    public async Task<List<DbMessage>> GetHistoryAsync(
        GetMessageHistoryRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidationHelper.ValidateNotNull(request, nameof(request));
        ValidationHelper.ValidateRequired(request.WorkflowType, nameof(request.WorkflowType));
        ValidationHelper.ValidateRequired(request.ParticipantId, nameof(request.ParticipantId));
        ValidationHelper.ValidateRequired(request.TenantId, nameof(request.TenantId));
        ValidationHelper.ValidatePositive(request.Page + 1, nameof(request.Page)); // +1 because page is 0-indexed
        ValidationHelper.ValidatePositive(request.PageSize, nameof(request.PageSize));
        
        // For page 1, fetch +1 message since we'll drop the latest (current) message
        var fetchSize = request.Page == 1 ? request.PageSize + 1 : request.PageSize;
        
        // Build query string with proper URL encoding
        var endpoint = $"{WorkflowConstants.ApiEndpoints.ConversationHistory}?" +
                      $"workflowId={Uri.EscapeDataString(request.WorkflowId ?? string.Empty)}" +
                      $"&workflowType={Uri.EscapeDataString(request.WorkflowType ?? string.Empty)}" +
                      $"&participantId={Uri.EscapeDataString(request.ParticipantId ?? string.Empty)}" +
                      $"&page={request.Page}" +
                      $"&pageSize={fetchSize}" +
                      $"&scope={Uri.EscapeDataString(request.Scope ?? string.Empty)}";

        // Only sent when asked for, so a caller that names no types gets exactly what it got before.
        if (request.IncludeTypes is { Count: > 0 })
        {
            endpoint += $"&includeTypes={Uri.EscapeDataString(string.Join(",", request.IncludeTypes.Distinct()))}";
        }

        _logger.LogDebug("Fetching message history from {Endpoint}", endpoint);

        // Create HTTP request with tenant header
        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, endpoint);
        httpRequest.Headers.TryAddWithoutValidation(WorkflowConstants.Headers.TenantId, request.TenantId);

        var response = await _httpClient.SendAsync(httpRequest, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            _logger.LogError(
                "Failed to fetch message history: StatusCode={StatusCode}, Error={Error}",
                response.StatusCode,
                error);
            throw new HttpRequestException(
                $"Failed to fetch message history. Status: {response.StatusCode}");
        }

        var messages = await response.Content.ReadFromJsonAsync<List<DbMessage>>(cancellationToken);

        if (messages == null)
        {
            _logger.LogWarning(
                "Message history deserialization returned null for WorkflowType={WorkflowType}, ParticipantId={ParticipantId}",
                request.WorkflowType,
                request.ParticipantId);
            return new List<DbMessage>();
        }

        // For page 1, drop the latest message (the current message being processed).
        // Tool-call records carry no request id and are never the current message, so they are
        // neither picked as the latest nor dropped with it.
        var latestMessage = request.Page == 1
            ? messages.Where(m => !ToolCallRecord.IsToolCall(m)).OrderByDescending(m => m.CreatedAt).FirstOrDefault()
            : null;
        if (latestMessage != null)
        {
            messages = messages
                .Where(m => ToolCallRecord.IsToolCall(m) || m.RequestId != latestMessage.RequestId)
                .ToList();
            
            _logger.LogDebug(
                "Message history fetched - (page 1): {Count} messages (dropped latest message)",
                messages.Count);
        }
        else
        {
            _logger.LogDebug(
                "Message history fetched - (page {Page}): {Count} messages",
                request.Page,
                messages.Count);
        }
        return messages;
    }

    /// <summary>
    /// Sends a chat or data message to a participant via the Xians platform API.
    /// </summary>
    /// <param name="request">The send message request containing all message parameters.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task SendAsync(
        SendMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        // Validate required parameters
        ValidationHelper.ValidateNotNull(request, nameof(request));
        ValidationHelper.ValidateRequired(request.ParticipantId, nameof(request.ParticipantId));
        ValidationHelper.ValidateRequired(request.WorkflowId, nameof(request.WorkflowId));
        ValidationHelper.ValidateRequired(request.WorkflowType, nameof(request.WorkflowType));
        ValidationHelper.ValidateRequired(request.RequestId, nameof(request.RequestId));
        ValidationHelper.ValidateRequired(request.TenantId, nameof(request.TenantId));
        ValidationHelper.ValidateRequired(request.Type, nameof(request.Type));
        
        // Validate message type using enum
        if (!MessageTypeExtensions.IsValidMessageType(request.Type))
        {
            var error = $"Invalid message type: {request.Type}. Allowed types: {string.Join(", ", MessageTypeExtensions.GetAllowedTypes())}";
            _logger.LogError(error);
            throw new ArgumentException(error, nameof(request.Type));
        }
        
        var type = request.Type.ToLower();

        // Retry logic with exponential backoff for rate limiting
        const int maxRetries = 3;
        var attempt = 0;
        
        while (true)
        {
            attempt++;
            
            try
            {
                await SendMessageInternalAsync(
                    request.ParticipantId, request.WorkflowId, request.WorkflowType, request.RequestId, request.Scope ?? string.Empty, 
                    request.Text ?? string.Empty, request.Data, request.TenantId, request.Authorization, request.ThreadId, request.Hint ?? string.Empty, request.TaskId, request.Origin, 
                    type, cancellationToken);
                
                _logger.LogDebug("Message sent successfully: RequestId={RequestId}, WorkflowId={WorkflowId}", request.RequestId,request.WorkflowId);
                return;
            }
            catch (RateLimitException ex) when (attempt < maxRetries)
            {
                var delaySeconds = Math.Min(ex.RetryAfterSeconds, 120); // Cap at 2 minutes
                
                _logger.LogWarning(
                    "Rate limit hit (attempt {Attempt}/{MaxRetries}). Waiting {DelaySeconds}s before retry. RequestId={RequestId}",
                    attempt,
                    maxRetries,
                    delaySeconds,
                    request.RequestId);
                
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            }
            catch (RateLimitException) when (attempt >= maxRetries)
            {
                _logger.LogError(
                    "Rate limit exceeded after {Attempts} attempts. RequestId={RequestId}",
                    maxRetries,
                    request.RequestId);
                throw; // Re-throw after exhausting retries
            }
        }
    }

    /// <summary>
    /// Stores one tool-call record in the participant's conversation. Storing the same call id again
    /// replaces the record.
    /// </summary>
    /// <exception cref="ToolCallTooLargeException">The arguments and result exceed the platform's size cap.</exception>
    /// <exception cref="ArgumentException">The platform rejected the record as invalid.</exception>
    public async Task SendToolCallAsync(
        SendToolCallRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidationHelper.ValidateNotNull(request, nameof(request));
        ValidationHelper.ValidateRequired(request.ParticipantId, nameof(request.ParticipantId));
        ValidationHelper.ValidateRequired(request.WorkflowId, nameof(request.WorkflowId));
        ValidationHelper.ValidateRequired(request.WorkflowType, nameof(request.WorkflowType));
        ValidationHelper.ValidateRequired(request.TenantId, nameof(request.TenantId));
        ValidationHelper.ValidateRequired(request.CallId, nameof(request.CallId));
        ValidationHelper.ValidateRequired(request.ToolName, nameof(request.ToolName));

        var payload = new
        {
            participantId = request.ParticipantId,
            workflowId = request.WorkflowId,
            workflowType = request.WorkflowType,
            scope = request.Scope,
            callId = request.CallId,
            toolName = request.ToolName,
            arguments = request.Arguments,
            result = request.Result
        };
        var endpoint = $"{WorkflowConstants.ApiEndpoints.ConversationOutbound}/tool-call";

        const int maxRetries = 3;
        for (var attempt = 1; ; attempt++)
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
            httpRequest.Content = JsonContent.Create(payload);
            httpRequest.Headers.TryAddWithoutValidation(WorkflowConstants.Headers.TenantId, request.TenantId);

            var response = await _httpClient.SendAsync(httpRequest, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                // Never log the arguments or the result.
                _logger.LogDebug("Tool-call record stored: CallId={CallId}, ToolName={ToolName}", request.CallId, request.ToolName);
                return;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var error = ExtractErrorMessage(body);
            _logger.LogWarning(
                "Tool-call record rejected: CallId={CallId}, ToolName={ToolName}, StatusCode={StatusCode}, Error={Error}",
                request.CallId, request.ToolName, response.StatusCode, error);

            switch (response.StatusCode)
            {
                case System.Net.HttpStatusCode.RequestEntityTooLarge:
                    throw new ToolCallTooLargeException(request.CallId, error);
                case System.Net.HttpStatusCode.BadRequest:
                    throw new ArgumentException($"Tool-call record rejected: {error}");
                case System.Net.HttpStatusCode.TooManyRequests when attempt < maxRetries:
                    var delaySeconds = Math.Min(ExtractRetryAfterSeconds(response, body), 120);
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
                    continue;
                default:
                    throw new HttpRequestException($"Failed to store tool-call record. Status: {response.StatusCode}");
            }
        }
    }

    /// <summary>Reads <c>{"error": "..."}</c> from a platform error response, or returns the body.</summary>
    private static string ExtractErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                return error.GetString() ?? body;
            }
        }
        catch (JsonException)
        {
            // Not JSON; use the body as it is.
        }
        return body;
    }

    /// <summary>
    /// Uploads any inline file bytes to the platform and sends an outbound File message that
    /// references them.
    /// </summary>
    /// <param name="request">The send file request containing the participant, routing info and files.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task SendFileAsync(
        SendFileRequest request,
        CancellationToken cancellationToken = default)
    {
        return _fileSendService.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Uploads any inline file bytes and returns the files as references, without sending a message.
    /// Lets the caller record the upload before attempting the outbound message, so a failed send
    /// can be retried without storing the bytes twice.
    /// </summary>
    /// <param name="request">The send file request containing the participant, routing info and files.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<List<UploadedFile>> UploadFilesAsync(
        SendFileRequest request,
        CancellationToken cancellationToken = default)
    {
        return _fileSendService.UploadAndGetReferencesAsync(request, cancellationToken);
    }

    /// <summary>
    /// Internal method that performs the actual HTTP request to send a message.
    /// </summary>
    private async Task SendMessageInternalAsync(
        string participantId,
        string workflowId,
        string workflowType,
        string requestId,
        string scope,
        string text,
        object? data,
        string tenantId,
        string? authorization,
        string? threadId,
        string hint,
        string? taskId,
        string? origin,
        string type,
        CancellationToken cancellationToken)
    {
        // Build payload
        var payload = new
        {
            participantId,
            workflowId,
            workflowType,
            requestId,
            scope,
            data,
            authorization,
            text,
            threadId,
            hint,
            taskId,
            origin
        };

        // Use endpoint: api/agent/conversation/outbound/{type}
        var endpoint = $"{WorkflowConstants.ApiEndpoints.ConversationOutbound}/{type}";

        _logger.LogTrace(
            "Posting to {Endpoint}: TextLength={TextLength}",
            endpoint,
            text?.Length ?? 0);

        // Create HTTP request with tenant header
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Content = JsonContent.Create(payload);
        httpRequest.Headers.TryAddWithoutValidation(WorkflowConstants.Headers.TenantId, tenantId);

        var response = await _httpClient.SendAsync(httpRequest, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            _logger.LogError(
                "Message send failed: StatusCode={StatusCode}, Error={Error}",
                response.StatusCode,
                error);

            // Handle rate limiting specially
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                var retryAfterSeconds = ExtractRetryAfterSeconds(response, error);
                throw new RateLimitException(
                    $"Rate limit exceeded. Retry after {retryAfterSeconds} seconds.",
                    retryAfterSeconds,
                    (int)response.StatusCode);
            }

            throw new HttpRequestException(
                $"Failed to send message. Status: {response.StatusCode}");
        }
    }

    /// <summary>
    /// Retrieves the last task ID for a conversation from the server.
    /// </summary>
    /// <param name="request">The get last task ID request containing workflow type, participant ID, scope, and tenant ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The last task ID string, or null if not found.</returns>
    public async Task<string?> GetLastTaskIdAsync(
        GetLastTaskIdRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidationHelper.ValidateNotNull(request, nameof(request));
        ValidationHelper.ValidateRequired(request.WorkflowId, nameof(request.WorkflowId));
        ValidationHelper.ValidateRequired(request.ParticipantId, nameof(request.ParticipantId));
        ValidationHelper.ValidateRequired(request.TenantId, nameof(request.TenantId));

        // Build query string with proper URL encoding
        var endpoint = $"{WorkflowConstants.ApiEndpoints.ConversationLastTaskId}?" +
                      $"workflowId={Uri.EscapeDataString(request.WorkflowId ?? string.Empty)}" +
                      $"&participantId={Uri.EscapeDataString(request.ParticipantId ?? string.Empty)}" +
                      $"&scope={Uri.EscapeDataString(request.Scope ?? string.Empty)}";

        _logger.LogTrace("Fetching last task ID from {Endpoint}", endpoint);

        // Create HTTP request with tenant header
        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, endpoint);
        httpRequest.Headers.TryAddWithoutValidation(WorkflowConstants.Headers.TenantId, request.TenantId);

        var response = await _httpClient.SendAsync(httpRequest, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            _logger.LogError(
                "Failed to fetch last task ID: StatusCode={StatusCode}, Error={Error}",
                response.StatusCode,
                error);
            throw new HttpRequestException(
                $"Failed to fetch last task ID. Status: {response.StatusCode}");
        }

        // Handle empty response (no task ID available)
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength == 0 || contentLength == null)
        {
            var rawContent = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(rawContent))
            {
                _logger.LogDebug(
                    "No task ID available: WorkflowId={WorkflowId}, ParticipantId={ParticipantId}",
                    request.WorkflowId,
                    request.ParticipantId);
                return null;
            }
        }

        string? taskId = null;
        try
        {
            taskId = await response.Content.ReadFromJsonAsync<string?>(cancellationToken);
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, 
                "Failed to parse task ID JSON, treating as no task ID available: WorkflowId={WorkflowId}, ParticipantId={ParticipantId}",
                request.WorkflowId,
                request.ParticipantId);
            return null;
        }

        _logger.LogDebug(
            "Last task ID fetched: WorkflowId={WorkflowId}, ParticipantId={ParticipantId}, Found={Found}",
            request.WorkflowId,
            request.ParticipantId,
            taskId != null);

        return taskId;
    }

    /// <summary>
    /// Extracts the retry-after duration from the HTTP response.
    /// Checks both the Retry-After header and the response body.
    /// </summary>
    private int ExtractRetryAfterSeconds(HttpResponseMessage response, string errorBody)
    {
        // First, check the Retry-After header
        if (response.Headers.TryGetValues("Retry-After", out var retryAfterValues))
        {
            var retryAfterValue = retryAfterValues.FirstOrDefault();
            if (!string.IsNullOrEmpty(retryAfterValue) && int.TryParse(retryAfterValue, out var headerSeconds))
            {
                _logger.LogDebug("Retry-After header found: {Seconds} seconds", headerSeconds);
                return headerSeconds;
            }
        }

        // Fall back to parsing the error body JSON
        try
        {
            using var doc = JsonDocument.Parse(errorBody);
            if (doc.RootElement.TryGetProperty("retryAfter", out var retryAfterElement))
            {
                if (retryAfterElement.ValueKind == JsonValueKind.String &&
                    int.TryParse(retryAfterElement.GetString(), out var stringSeconds))
                {
                    _logger.LogDebug("retryAfter from error body: {Seconds} seconds", stringSeconds);
                    return stringSeconds;
                }
                else if (retryAfterElement.ValueKind == JsonValueKind.Number)
                {
                    var numberSeconds = retryAfterElement.GetInt32();
                    _logger.LogDebug("retryAfter from error body: {Seconds} seconds", numberSeconds);
                    return numberSeconds;
                }
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse error body for retryAfter value");
        }

        // Default to 60 seconds if we can't parse it
        _logger.LogWarning("Could not extract retry-after duration, defaulting to 60 seconds");
        return 60;
    }
}

