using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Converters;
using Temporalio.Exceptions;
using Temporalio.Testing;
using Xians.Lib.Agents.Messaging;
using Xians.Lib.Temporal.Workflows.Messaging;
using Xians.Lib.Temporal.Workflows.Messaging.Models;

namespace Xians.Lib.Tests.UnitTests.Agents;

/// <summary>
/// #639: tool-call records and history message types (AC13-AC16).
///
/// dotnet test --filter "FullyQualifiedName~ToolCallHistoryTests"
/// </summary>
public class ToolCallHistoryTests
{
    private const string ServerHistoryJson = """
        [
          { "id": "m3", "threadId": "t1", "createdAt": "2026-11-30T10:00:03Z", "direction": "Outgoing",
            "text": "", "data": { "callId": "call-1", "toolName": "create_bookings",
              "arguments": { "dates": ["2026-12-01", "2026-12-02"] }, "result": { "ids": ["B-1", "B-2"] } },
            "participantId": "user@example.com", "workflowId": "test-tenant:Agent:Conversational", "workflowType": "Agent:Conversational",
            "messageType": "ToolCall", "toolCallId": "call-1" },
          { "id": "m2", "threadId": "t1", "createdAt": "2026-11-30T10:00:02Z", "direction": "Incoming",
            "text": "delete those", "participantId": "user@example.com", "workflowId": "test-tenant:Agent:Conversational",
            "workflowType": "Agent:Conversational", "requestId": "req-current", "messageType": "Chat" },
          { "id": "m1", "threadId": "t1", "createdAt": "2026-11-30T10:00:01Z", "direction": "Outgoing",
            "text": "I booked both days.", "participantId": "user@example.com", "workflowId": "test-tenant:Agent:Conversational",
            "workflowType": "Agent:Conversational", "requestId": "req-previous", "messageType": "Chat" }
        ]
        """;

    // AC13
    [Fact]
    public async Task History_DeserializesMessageTypeAndToolCallRecord()
    {
        var handler = new RecordingHandler((_, _) => Json(ServerHistoryJson));
        var messages = await Service(handler).GetHistoryAsync(HistoryRequest(page: 2));

        Assert.Equal(["ToolCall", "Chat", "Chat"], messages.Select(m => m.MessageType));
        Assert.Null(messages[1].ToolCall);

        var record = messages[0].ToolCall;
        Assert.NotNull(record);
        Assert.Equal("call-1", record.CallId);
        Assert.Equal("create_bookings", record.ToolName);
        Assert.Equal(["2026-12-01", "2026-12-02"],
            record.Arguments!.Value.GetProperty("dates").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(["B-1", "B-2"], record.Result!.Value.GetProperty("ids").EnumerateArray().Select(d => d.GetString()));
    }

    // AC13: the record survives the activity result crossing into workflow code.
    [Fact]
    public async Task History_ToolCallRecordSurvivesTemporalPayloadRoundTrip()
    {
        var messages = JsonSerializer.Deserialize<List<DbMessage>>(ServerHistoryJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var payload = await DataConverter.Default.ToPayloadAsync(messages);
        var roundTripped = await DataConverter.Default.ToValueAsync<List<DbMessage>>(payload);

        Assert.Equal("ToolCall", roundTripped[0].MessageType);
        Assert.Equal("call-1", roundTripped[0].ToolCallId);
        Assert.Equal("create_bookings", roundTripped[0].ToolCall!.ToolName);
        Assert.Equal(["B-1", "B-2"], roundTripped[0].ToolCall!.Result!.Value.GetProperty("ids").EnumerateArray().Select(d => d.GetString()));
    }

    // AC14: without types the request is sent exactly as before.
    [Fact]
    public async Task History_WithoutTypes_SendsNoIncludeTypes()
    {
        var handler = new RecordingHandler((_, _) => Json("[]"));

        await Service(handler).GetHistoryAsync(HistoryRequest());
        var empty = HistoryRequest();
        empty.IncludeTypes = [];
        await Service(handler).GetHistoryAsync(empty);

        Assert.All(handler.Requests, r => Assert.DoesNotContain("includeTypes", r.Request.RequestUri!.Query));
    }

    // AC15
    [Fact]
    public async Task History_WithTypes_SendsThemOnce()
    {
        var handler = new RecordingHandler((_, _) => Json("[]"));
        var request = HistoryRequest();
        request.IncludeTypes = [HistoryMessageType.Chat, HistoryMessageType.ToolCall, HistoryMessageType.Chat];

        await Service(handler).GetHistoryAsync(request);

        Assert.Contains("&includeTypes=Chat%2CToolCall", Assert.Single(handler.Requests).Request.RequestUri!.Query);
    }

    // AC15: the types survive the activity argument crossing from workflow code.
    [Fact]
    public async Task HistoryRequest_IncludeTypesSurviveTemporalPayloadRoundTrip()
    {
        var request = HistoryRequest();
        request.IncludeTypes = [HistoryMessageType.Chat, HistoryMessageType.ToolCall];

        var payload = await DataConverter.Default.ToPayloadAsync(request);
        var roundTripped = await DataConverter.Default.ToValueAsync<GetMessageHistoryRequest>(payload);

        Assert.Equal([HistoryMessageType.Chat, HistoryMessageType.ToolCall], roundTripped.IncludeTypes);
    }

    // Page 1 drops the current message. A newer tool-call record must neither be taken for it nor dropped.
    [Fact]
    public async Task History_Page1_DropsCurrentMessageButKeepsNewerToolCallRecords()
    {
        var handler = new RecordingHandler((_, _) => Json(ServerHistoryJson));

        var messages = await Service(handler).GetHistoryAsync(HistoryRequest(page: 1));

        Assert.Equal(["m3", "m1"], messages.Select(m => m.Id));
    }

    // AC16, outside a workflow: the record reaches the server with every field.
    [Fact]
    public async Task SendToolCall_PostsTheRecord()
    {
        var handler = new RecordingHandler((_, _) => Json("\"thread-1\""));

        await Service(handler).SendToolCallAsync(ToolCallRequest(new { dates = new[] { "2026-12-01" } }, new { ok = true }));

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.EndsWith("api/agent/conversation/outbound/tool-call", request.RequestUri!.AbsolutePath);
        Assert.Equal("test-tenant", request.Headers.GetValues("X-Tenant-Id").Single());

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("call-1", root.GetProperty("callId").GetString());
        Assert.Equal("create_bookings", root.GetProperty("toolName").GetString());
        Assert.Equal("user@example.com", root.GetProperty("participantId").GetString());
        Assert.Equal("2026-12-01", root.GetProperty("arguments").GetProperty("dates")[0].GetString());
        Assert.True(root.GetProperty("result").GetProperty("ok").GetBoolean());
    }

    // AC16, outside a workflow: a size-cap rejection is a typed exception the agent can catch.
    [Fact]
    public async Task SendToolCall_OverCap_ThrowsToolCallTooLargeException()
    {
        var handler = new RecordingHandler((_, _) =>
            Json("""{"error":"Tool-call record exceeds 65536 bytes"}""", HttpStatusCode.RequestEntityTooLarge));

        var ex = await Assert.ThrowsAsync<ToolCallTooLargeException>(
            () => Service(handler).SendToolCallAsync(ToolCallRequest(new { }, new { big = "x" })));

        Assert.Equal("call-1", ex.CallId);
        Assert.Equal(65536, ex.MaxBytes);
        Assert.Equal("Tool-call record exceeds 65536 bytes", ex.Message);
        Assert.True(ex.NonRetryable);
    }

    [Fact]
    public async Task SendToolCall_BadRequest_ThrowsArgumentException()
    {
        var handler = new RecordingHandler((_, _) =>
            Json("""{"error":"callId and toolName are required"}""", HttpStatusCode.BadRequest));

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => Service(handler).SendToolCallAsync(ToolCallRequest(new { }, null)));

        Assert.Contains("callId and toolName are required", ex.Message);
    }

    // AC16, inside a workflow the call runs as this activity: the rejection stays typed and non-retryable.
    [Fact]
    public async Task SendToolCallActivity_OverCap_FailsNonRetryablyWithItsErrorType()
    {
        var handler = new RecordingHandler((_, _) =>
            Json("""{"error":"Tool-call record exceeds 65536 bytes"}""", HttpStatusCode.RequestEntityTooLarge));
        var activities = new MessageActivities(new HttpClient(handler) { BaseAddress = new Uri("http://localhost") });

        var ex = await Assert.ThrowsAsync<ToolCallTooLargeException>(() =>
            new ActivityEnvironment().RunAsync(() => activities.SendToolCallAsync(ToolCallRequest(new { }, new { }))));

        Assert.True(ex.NonRetryable);
        Assert.Equal(nameof(ToolCallTooLargeException), ex.ErrorType);
    }

    [Fact]
    public async Task SendToolCallActivity_BadRequest_FailsNonRetryably()
    {
        var handler = new RecordingHandler((_, _) => Json("""{"error":"bad"}""", HttpStatusCode.BadRequest));
        var activities = new MessageActivities(new HttpClient(handler) { BaseAddress = new Uri("http://localhost") });

        var ex = await Assert.ThrowsAsync<ApplicationFailureException>(() =>
            new ActivityEnvironment().RunAsync(() => activities.SendToolCallAsync(ToolCallRequest(new { }, null))));

        Assert.True(ex.NonRetryable);
    }

    // AC16, back in workflow code: the activity failure is rebuilt as the typed exception.
    [Fact]
    public void FromFailure_RebuildsTheTypedExceptionFromAnActivityFailure()
    {
        var failure = new ApplicationFailureException(
            "Tool-call record exceeds 65536 bytes", errorType: nameof(ToolCallTooLargeException),
            nonRetryable: true, details: new object[] { "call-7" });

        var rebuilt = ToolCallTooLargeException.FromFailure(failure);

        Assert.NotNull(rebuilt);
        Assert.Equal("call-7", rebuilt.CallId);
        Assert.Equal(65536, rebuilt.MaxBytes);
        Assert.Null(ToolCallTooLargeException.FromFailure(new ApplicationFailureException("other", errorType: "Other")));
    }

    [Fact]
    public async Task SendToolCallRequest_ArgumentsSurviveTemporalPayloadRoundTrip()
    {
        var request = ToolCallRequest(new { dates = new[] { "2026-12-01" } }, new { count = 2 });

        var payload = await DataConverter.Default.ToPayloadAsync(request);
        var roundTripped = await DataConverter.Default.ToValueAsync<SendToolCallRequest>(payload);

        var arguments = Assert.IsType<JsonElement>(roundTripped.Arguments);
        Assert.Equal("2026-12-01", arguments.GetProperty("dates")[0].GetString());
        Assert.Equal(2, Assert.IsType<JsonElement>(roundTripped.Result).GetProperty("count").GetInt32());
    }

    #region Helpers

    private static MessageService Service(RecordingHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost") }, NullLogger.Instance);

    private static GetMessageHistoryRequest HistoryRequest(int page = 2) => new()
    {
        WorkflowId = "test-tenant:Agent:Conversational",
        WorkflowType = "Agent:Conversational",
        ParticipantId = "user@example.com",
        TenantId = "test-tenant",
        Page = page,
        PageSize = 10
    };

    private static SendToolCallRequest ToolCallRequest(object? arguments, object? result) => new()
    {
        ParticipantId = "user@example.com",
        WorkflowId = "test-tenant:Agent:Conversational",
        WorkflowType = "Agent:Conversational",
        TenantId = "test-tenant",
        CallId = "call-1",
        ToolName = "create_bookings",
        Arguments = arguments,
        Result = result
    };

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class RecordingHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return responder(request, body);
        }
    }

    #endregion
}
