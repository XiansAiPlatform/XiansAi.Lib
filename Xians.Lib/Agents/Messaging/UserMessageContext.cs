using Microsoft.Extensions.Logging;
using Xians.Lib.Agents.Core;
using Xians.Lib.Agents.Metrics;
using Xians.Lib.Temporal.Workflows.Messaging.Models;

namespace Xians.Lib.Agents.Messaging;

/// <summary>
/// Context provided to user message handlers.
/// Contains message-specific information and messaging operations.
/// For agent-wide operations (Knowledge, Documents, Schedules), use XiansContext.CurrentAgent or XiansContext.CurrentWorkflow.
/// All operations are workflow-aware and handle both workflow and activity contexts.
/// 
/// Access message properties (ParticipantId, RequestId, TenantId, etc.) via the Message property.
/// </summary>
public class UserMessageContext
{
    private readonly Dictionary<string, string>? _metadata;
    private readonly MessageActivityExecutor? _executor;
    private readonly ILogger<UserMessageContext> _logger;
    private readonly string? _cachedWorkflowId;

    /// <summary>
    /// Gets the current message with text, data, and context information.
    /// Use this to access ParticipantId, RequestId, TenantId, Scope, Hint, ThreadId, Data, Authorization, etc.
    /// </summary>
    public virtual CurrentMessage Message { get; protected set; }

    /// <summary>
    /// Gets the optional metadata for the message.
    /// </summary>
    public Dictionary<string, string>? Metadata => _metadata;

    /// <summary>
    /// Gets a metrics builder for tracking usage metrics, pre-initialized with this message context.
    /// Automatically populates TenantId, ParticipantId, WorkflowId, RequestId, AgentName, and ActivationName.
    /// </summary>
    /// <example>
    /// <code>
    /// await context.Metrics
    ///     .ForModel("gpt-4")
    ///     .WithMetric("tokens", "total", 150, "tokens")
    ///     .ReportAsync();
    /// </code>
    /// </example>
    public ContextAwareUsageReportBuilder Metrics => XiansContext.CurrentAgent.Metrics.Track(this);

    /// <summary>
    /// When set to true, prevents messages from being sent to the user.
    /// Useful when you want to process messages without generating responses.
    /// </summary>
    public bool SkipResponse { get; set; } = false;

    internal UserMessageContext(
        string text, 
        string participantId, 
        string requestId, 
        string? scope,
        string? hint,
        object? data,
        string tenantId,
        string? authorization = null,
        string? threadId = null,
        Dictionary<string, string>? metadata = null)
    {
        _metadata = metadata;
        _logger = Common.Infrastructure.LoggerFactory.CreateLogger<UserMessageContext>();

        // Cache workflow ID from context if available
        _cachedWorkflowId = XiansContext.SafeWorkflowId;

        // Initialize current message with context
        Message = new CurrentMessage(
            text, participantId, requestId, scope, hint, data, tenantId, authorization, threadId);

        // Initialize executor for context-aware execution
        var agent = XiansContext.CurrentAgent;
        var executorLogger = Common.Infrastructure.LoggerFactory.CreateLogger<MessageActivityExecutor>();
        _executor = new MessageActivityExecutor(agent, executorLogger);
    }

    /// <summary>
    /// Sends a simple text reply to the user.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="text">The text content to send.</param>
    public virtual async Task ReplyAsync(string text)
    {
        await SendMessageToUserAsync(text, null);
    }

    /// <summary>
    /// Sends a text reply with a file in the same conversation message (one Agent Studio bubble).
    /// Equivalent to <see cref="SendFileAsync(UploadedFile, string?)"/>.
    /// </summary>
    /// <remarks>
    /// Named separately from <see cref="ReplyAsync(string, object?)"/> rather than overloading it:
    /// an <c>UploadedFile</c> overload of <c>ReplyAsync</c> would make <c>ReplyAsync(text, null)</c>
    /// ambiguous and break existing callers at compile time.
    /// </remarks>
    public virtual Task ReplyWithFileAsync(string text, UploadedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return SendFileAsync(file, text);
    }

    /// <summary>
    /// Sends a text reply, optionally with files in the same conversation message (one Agent Studio bubble).
    /// When <paramref name="files"/> is null or empty, this is a normal chat reply.
    /// When files are present, equivalent to <see cref="SendFileAsync(IReadOnlyList{UploadedFile}, string?)"/>.
    /// </summary>
    public virtual Task ReplyWithFilesAsync(string text, IReadOnlyList<UploadedFile>? files)
    {
        if (files is { Count: > 0 })
        {
            return SendFileAsync(files, text);
        }

        return ReplyAsync(text);
    }

    /// <summary>
    /// Sends a chat reply with both text and data to the user.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="text">The text content to send.</param>
    /// <param name="data">The data object to send.</param>
    public virtual async Task ReplyAsync(string text, object? data)
    {
        await SendMessageToUserAsync(text, data);
    }

    /// <summary>
    /// Sends data message to the user with optional text content.
    /// Primarily for sending structured data responses.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="data">The data object to send.</param>
    /// <param name="content">Optional text content to accompany the data.</param>
    public virtual async Task SendDataAsync(object data, string? content = null)
    {
        await SendMessageToUserAsync(content ?? string.Empty, data, "Data");
    }

    /// <summary>
    /// Sends a reasoning message to the user. Used for streaming agent reasoning/thinking steps.
    /// The frontend can display these intermediate actions until the agent responds.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="data">The reasoning data to send.</param>
    /// <param name="content">Optional text content to accompany the reasoning.</param>
    public virtual async Task SendReasoningAsync(object data, string? content = null)
    {
        await SendMessageToUserAsync(content ?? string.Empty, data, "reasoning");
    }

    /// <summary>
    /// Sends a tool execution message to the user. Used for streaming tool call steps.
    /// The frontend can display these intermediate actions until the agent responds.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="data">The tool execution data to send.</param>
    /// <param name="content">Optional text content to accompany the tool execution.</param>
    public virtual async Task SendToolExecAsync(object data, string? content = null)
    {
        await SendMessageToUserAsync(content ?? string.Empty, data, "tool");
    }

    /// <summary>
    /// Sends a file the agent produced (raw bytes) to the user.
    /// Works in both workflow and activity contexts.
    /// </summary>
    public virtual Task SendFileAsync(
        byte[] content,
        string fileName,
        string? contentType = null,
        string? text = null)
    {
        return SendFileAsync(UploadedFile.FromBytes(content, fileName, contentType), text);
    }

    /// <summary>
    /// Sends a single file to the user. If <see cref="UploadedFile.FileId"/> is set, the file is
    /// forwarded by reference and not re-uploaded.
    /// Works in both workflow and activity contexts.
    /// </summary>
    public virtual Task SendFileAsync(UploadedFile file, string? text = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return SendFileAsync(new[] { file }, text);
    }

    /// <summary>
    /// Sends one or more files to the user (maximum 5). Files with a <see cref="UploadedFile.FileId"/>
    /// are forwarded without a second GridFS write; others are uploaded first.
    /// Works in both workflow and activity contexts, but from workflow code the bytes of new files
    /// pass through a Temporal payload and are therefore limited to 1,500,000 base64 characters in
    /// total, which is roughly 1.1 MB of file bytes.
    /// </summary>
    public virtual async Task SendFileAsync(IReadOnlyList<UploadedFile> files, string? text = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        if (SkipResponse)
        {
            _logger.LogDebug(
                "Skipping file send due to SkipResponse flag: ParticipantId={ParticipantId}, RequestId={RequestId}",
                Message.ParticipantId,
                Message.RequestId);
            return;
        }

        if (_executor == null)
        {
            throw new InvalidOperationException("MessageActivityExecutor is not available. This typically means the context was created outside a workflow and no agent is registered.");
        }

        var request = new SendFileRequest
        {
            ParticipantId = Message.ParticipantId,
            WorkflowId = _cachedWorkflowId ?? string.Empty,
            WorkflowType = XiansContext.WorkflowType,
            RequestId = Message.RequestId,
            Scope = Message.Scope,
            ThreadId = Message.ThreadId,
            Authorization = Message.Authorization,
            Hint = Message.Hint,
            Origin = null,
            TenantId = Message.TenantId,
            Text = text ?? string.Empty,
            Files = files
        };

        await _executor.SendFileAsync(request);
    }

    /// <summary>
    /// Retrieves paginated chat history for this conversation from the server.
    /// For system-scoped agents, uses tenant ID from workflow context.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="page">The page number to retrieve (default: 1).</param>
    /// <param name="pageSize">The number of messages per page (default: 10).</param>
    /// <returns>A list of DbMessage objects representing the chat history.</returns>
    public virtual Task<List<DbMessage>> GetChatHistoryAsync(int page = 1, int pageSize = 10)
    {
        return GetChatHistoryAsync(page, pageSize, includeTypes: null);
    }

    /// <summary>
    /// Retrieves paginated history of the given message types, newest first, in one list. Each message
    /// carries its <see cref="DbMessage.MessageType"/>; a tool-call record also has <see cref="DbMessage.ToolCall"/>.
    /// Null or empty <paramref name="includeTypes"/> behaves exactly like <see cref="GetChatHistoryAsync(int, int)"/>.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="page">The page number to retrieve.</param>
    /// <param name="pageSize">The number of messages per page, counting every returned type.</param>
    /// <param name="includeTypes">The message types to return, for example Chat and ToolCall.</param>
    public virtual async Task<List<DbMessage>> GetChatHistoryAsync(
        int page, int pageSize, IReadOnlyCollection<HistoryMessageType>? includeTypes)
    {
        
        Console.WriteLine($"***** Fetching chat history: WorkflowId={_cachedWorkflowId}, ParticipantId={Message.ParticipantId}, Page={page}, PageSize={pageSize}, Tenant={Message.TenantId}");
        _logger.LogDebug(
            "Fetching chat history: WorkflowId={WorkflowId}, ParticipantId={ParticipantId}, Page={Page}, PageSize={PageSize}, Tenant={Tenant}",
            _cachedWorkflowId,
            Message.ParticipantId,
            page,
            pageSize,
            Message.TenantId);

        // Shared business logic: Build request
        var request = BuildMessageHistoryRequest( page, pageSize);
        request.IncludeTypes = includeTypes is { Count: > 0 } ? includeTypes.ToList() : null;

        // Context-aware execution via executor
        if (_executor == null)
        {
            throw new InvalidOperationException("MessageActivityExecutor is not available. This typically means the context was created outside a workflow and no agent is registered.");
        }
        var messages = await _executor.GetHistoryAsync(request);

        _logger.LogDebug(
            "Chat history retrieved: {Count} messages, Tenant={Tenant}",
            messages.Count,
            Message.TenantId);

        return messages;
    }

    /// <summary>
    /// Stores a tool call the agent made in this conversation, so the agent can read it back with
    /// <c>GetChatHistoryAsync(page, pageSize, [HistoryMessageType.Chat, HistoryMessageType.ToolCall])</c>
    /// on a later turn. Users never see it. Storing the same <paramref name="callId"/> again replaces the
    /// record, so the call can be stored first and its result added after it.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <param name="callId">The model's id for this call, unique within the conversation.</param>
    /// <param name="toolName">The name of the tool that was called.</param>
    /// <param name="arguments">The arguments, serialized as JSON and returned exactly as given.</param>
    /// <param name="result">The result, serialized as JSON; null when it is not known yet.</param>
    /// <exception cref="ToolCallTooLargeException">
    /// Arguments and result together exceed the platform's size cap; nothing was stored. Trim and store again.
    /// </exception>
    public virtual async Task SendToolCallAsync(string callId, string toolName, object? arguments, object? result = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        if (_executor == null)
        {
            throw new InvalidOperationException("MessageActivityExecutor is not available. This typically means the context was created outside a workflow and no agent is registered.");
        }

        var request = new SendToolCallRequest
        {
            ParticipantId = Message.ParticipantId,
            WorkflowId = _cachedWorkflowId ?? XiansContext.WorkflowId ?? throw new InvalidOperationException("WorkflowId is required"),
            WorkflowType = XiansContext.WorkflowType,
            Scope = Message.Scope,
            TenantId = Message.TenantId,
            CallId = callId,
            ToolName = toolName,
            Arguments = arguments,
            Result = result
        };

        await _executor.SendToolCallAsync(request);
    }

    /// <summary>
    /// Retrieves the last task ID for this conversation from the server.
    /// For system-scoped agents, uses tenant ID from workflow context.
    /// Works in both workflow and activity contexts.
    /// </summary>
    /// <returns>The last task ID string, or null if not found.</returns>
    public virtual async Task<string?> GetLastTaskIdAsync()
    {
        
        _logger.LogDebug(
            "Fetching last task ID: WorkflowId={WorkflowId}, ParticipantId={ParticipantId}, Tenant={Tenant}",
            XiansContext.WorkflowId,
            Message.ParticipantId,
            Message.TenantId);

        // Shared business logic: Build request
        var request = BuildLastTaskIdRequest();

        // Context-aware execution via executor
        if (_executor == null)
        {
            throw new InvalidOperationException("MessageActivityExecutor is not available. This typically means the context was created outside a workflow and no agent is registered.");
        }
        var taskId = await _executor.GetLastTaskIdAsync(request);

        _logger.LogDebug(
            "Last task ID retrieved: Found={Found}, Tenant={Tenant}",
            taskId != null,
            Message.TenantId);

        return taskId;
    }


    /// <summary>
    /// Internal method to send messages back to the user.
    /// Context-aware: Uses activity in workflow, direct service call in activity.
    /// </summary>
    private async Task SendMessageToUserAsync(string content, object? data, string messageType = "Chat")
    {
        // Shared business logic: Check skip response flag
        if (SkipResponse)
        {
            _logger.LogDebug(
                "Skipping message send due to SkipResponse flag: ParticipantId={ParticipantId}, RequestId={RequestId}",
                Message.ParticipantId,
                Message.RequestId);
            return;
        }

        _logger.LogDebug(
            "Preparing to send message: ParticipantId={ParticipantId}, RequestId={RequestId}, ContentLength={ContentLength}, Tenant={Tenant}",
            Message.ParticipantId,
            Message.RequestId,
            content.Length,
            Message.TenantId);
        
        // Shared business logic: Build request
        var request = BuildSendMessageRequest(content, data, messageType);

        // Context-aware execution via executor
        if (_executor == null)
        {
            throw new InvalidOperationException("MessageActivityExecutor is not available. This typically means the context was created outside a workflow and no agent is registered.");
        }
        await _executor.SendMessageAsync(request);

        _logger.LogDebug(
            "Message sent successfully: ParticipantId={ParticipantId}, RequestId={RequestId}",
            Message.ParticipantId,
            Message.RequestId);
    }

    #region Shared Business Logic Methods

    /// <summary>
    /// Builds a message history request.
    /// Shared business logic used by GetChatHistoryAsync.
    /// </summary>
    private GetMessageHistoryRequest BuildMessageHistoryRequest( int page, int pageSize)
    {
        return new GetMessageHistoryRequest
        {
            WorkflowId = _cachedWorkflowId ?? XiansContext.WorkflowId ?? throw new InvalidOperationException("WorkflowId is required"),
            WorkflowType = XiansContext.WorkflowType,
            ParticipantId = Message.ParticipantId,
            Scope = Message.Scope,
            TenantId = Message.TenantId,
            Page = page,
            PageSize = pageSize
        };
    }

    /// <summary>
    /// Builds a last task ID request.
    /// Shared business logic used by GetLastTaskIdAsync.
    /// </summary>
    private GetLastTaskIdRequest BuildLastTaskIdRequest()
    {
        return new GetLastTaskIdRequest
        {
            WorkflowId = _cachedWorkflowId ?? string.Empty,
            ParticipantId = Message.ParticipantId,
            Scope = Message.Scope,
            TenantId = Message.TenantId
        };
    }

    /// <summary>
    /// Builds a send message request.
    /// Shared business logic used by SendMessageToUserAsync.
    /// </summary>
    private SendMessageRequest BuildSendMessageRequest(string content, object? data, string messageType)
    {
        return new SendMessageRequest
        {
            ParticipantId = Message.ParticipantId,
            WorkflowId = _cachedWorkflowId ?? string.Empty,
            WorkflowType = XiansContext.WorkflowType,
            Text = content,
            Data = data ?? Message.Data,
            RequestId = Message.RequestId,
            Scope = Message.Scope,
            ThreadId = Message.ThreadId,
            Authorization = Message.Authorization,
            Hint = Message.Hint,
            Origin = null,
            Type = messageType,
            TenantId = Message.TenantId
        };
    }

    #endregion
}

