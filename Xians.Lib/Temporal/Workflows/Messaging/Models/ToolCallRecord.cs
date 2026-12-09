using System.Text.Json;

namespace Xians.Lib.Temporal.Workflows.Messaging.Models;

/// <summary>
/// Message types an agent can ask for when it reads conversation history.
/// </summary>
public enum HistoryMessageType
{
    Chat,
    Tool,
    Reasoning,
    /// <summary>Tool-call records the agent stored with <c>SendToolCallAsync</c>. Never shown to users.</summary>
    ToolCall
}

/// <summary>
/// One tool call an agent made: its call id, tool name, arguments and result, exactly as stored.
/// Converting it into a model provider's message format is left to the agent.
/// </summary>
public sealed record ToolCallRecord(string CallId, string ToolName, JsonElement? Arguments, JsonElement? Result)
{
    internal const string MessageTypeName = nameof(HistoryMessageType.ToolCall);

    internal static bool IsToolCall(DbMessage message) =>
        string.Equals(message.MessageType, MessageTypeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the record from a history message, or returns null when the message is not a tool-call
    /// record or its payload is missing the call id or tool name.
    /// </summary>
    public static ToolCallRecord? FromMessage(DbMessage message)
    {
        if (!IsToolCall(message) || message.Data == null)
        {
            return null;
        }

        var data = message.Data is JsonElement element ? element : JsonSerializer.SerializeToElement(message.Data);
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var callId = ReadString(data, "callId") ?? message.ToolCallId;
        var toolName = ReadString(data, "toolName");
        if (string.IsNullOrEmpty(callId) || string.IsNullOrEmpty(toolName))
        {
            return null;
        }

        return new ToolCallRecord(callId, toolName, ReadValue(data, "arguments"), ReadValue(data, "result"));
    }

    private static string? ReadString(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement? ReadValue(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.Clone() : null;
}
