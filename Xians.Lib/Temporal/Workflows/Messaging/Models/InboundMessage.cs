using System.Text.Json.Serialization;
using Temporalio.Workflows;

namespace Xians.Lib.Temporal.Workflows.Messaging.Models;

/// <summary>
/// Represents an inbound message signal from the Xians platform.
/// Matches the structure sent by the server.
/// </summary>
public class InboundMessage
{
    public required InboundMessagePayload Payload { get; set; }
    public required string SourceAgent { get; set; }
    public required string SourceWorkflowId { get; set; }
    public required string SourceWorkflowType { get; set; }
}

/// <summary>
/// Payload of an inbound message.
/// Must match MessagePayload structure from XiansAi.Lib.Src/Messenging/Models.cs
/// </summary>
public class InboundMessagePayload
{
    public required string Agent { get; set; }
    public required string ThreadId { get; set; }
    public required string ParticipantId { get; set; }
    public string? InitiatedBy { get; set; }
    public string? Authorization { get; set; }
    public required string Text { get; set; }

    private string? _requestId;
    public required string RequestId
    {

        get => string.IsNullOrEmpty(_requestId) ? $"generated-{(Workflow.InWorkflow ? Workflow.NewGuid().ToString() : Guid.NewGuid().ToString())}" : _requestId;
        set => _requestId = value;
    }

    public required string Hint { get; set; }
    public required string Scope { get; set; }
    public required object Data { get; set; }
    public required string Type { get; set; }
    public List<DbMessage>? History { get; set; }

    /// <summary>
    /// Optional metadata (e.g. Inbound HTTP headers form webhooks).
    /// </summary>
    public Dictionary<string, string>? Metadata { get; set; }
}

/// <summary>
/// Database message structure for conversation history.
/// Matches DbMessage from XiansAi.Lib.Src/Messenging/Models.cs
/// </summary>
public class DbMessage
{
    public string Id { get; set; } = null!;
    public required string ThreadId { get; set; }
    public required DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public required string Direction { get; set; }
    public string? Text { get; set; }
    public string? Status { get; set; }
    public object? Data { get; set; }
    public required string ParticipantId { get; set; }
    public required string WorkflowId { get; set; }
    public required string WorkflowType { get; set; }
    public string? RequestId { get; set; }

    /// <summary>
    /// The message type as the server names it, for example <c>Chat</c>, <c>Tool</c>, <c>Reasoning</c>
    /// or <c>ToolCall</c>. Null only for messages stored before the platform recorded a type.
    /// </summary>
    public string? MessageType { get; set; }

    /// <summary>The call id of a tool-call record; null for every other message.</summary>
    public string? ToolCallId { get; set; }

    /// <summary>
    /// The tool call this message records when <see cref="MessageType"/> is <c>ToolCall</c>; otherwise null.
    /// </summary>
    [JsonIgnore]
    public ToolCallRecord? ToolCall => ToolCallRecord.FromMessage(this);
}


