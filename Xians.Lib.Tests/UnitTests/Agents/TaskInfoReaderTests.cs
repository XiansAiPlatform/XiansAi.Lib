using System.Text.Json;
using Temporalio.Converters;
using Xians.Lib.Agents.Tasks;
using Xians.Lib.Agents.Tasks.Models;
using static Xians.Lib.Agents.Tasks.TaskInfoReader;

namespace Xians.Lib.Tests.UnitTests.Agents;

/// <summary>
/// Issue #707: task info rebuilt from history must match what TaskWorkflow.GetTaskInfo
/// would return, so closed tasks can be read after their worker is retired.
///
/// dotnet test --filter "FullyQualifiedName~TaskInfoReaderTests"
/// </summary>
public class TaskInfoReaderTests
{
    private static TaskWorkflowRequest Request(string? draft = "draft", string[]? actions = null, Dictionary<string, object>? metadata = null) => new()
    {
        Title = "Approve order",
        Description = "Check the order",
        DescriptionType = TaskDescriptionType.Markdown,
        TaskName = "task",
        DraftWork = draft,
        ParticipantId = "user-1",
        Actions = actions,
        Metadata = metadata
    };

    [Fact]
    public void Rebuild_CompletedTask_UsesRequestAndResult()
    {
        var info = Rebuild(
            Request(actions: ["approve", "reject", "hold"]),
            [new TaskSignal("UpdateDraft", Draft: "edited"), new TaskSignal("PerformAction", Action: new TaskActionRequest { Action = "approve", Comment = "ok" })],
            new TaskWorkflowResult { InitialWork = "draft", FinalWork = "edited", PerformedAction = "approve", Comment = "ok", Completed = true });

        Assert.Equal("Approve order", info.Title);
        Assert.Equal("Check the order", info.Description);
        Assert.Equal(TaskDescriptionType.Markdown, info.DescriptionType);
        Assert.Equal("user-1", info.ParticipantId);
        Assert.Equal("draft", info.InitialWork);
        Assert.Equal("edited", info.FinalWork);
        Assert.Equal("approve", info.PerformedAction);
        Assert.Equal("ok", info.Comment);
        Assert.True(info.IsCompleted);
        Assert.False(info.TimedOut);
        Assert.Equal(["approve", "reject", "hold"], info.AvailableActions!);
    }

    [Fact]
    public void Rebuild_TimedOutTask_HasNoActionAndIsNotCompleted()
    {
        var info = Rebuild(
            Request(),
            [],
            new TaskWorkflowResult { InitialWork = "draft", FinalWork = "draft", TimedOut = true, Completed = false });

        Assert.True(info.TimedOut);
        Assert.False(info.IsCompleted);
        Assert.Null(info.PerformedAction);
        Assert.Null(info.Comment);
    }

    [Fact]
    public void Rebuild_TerminatedTask_UsesTheLatestDraft()
    {
        var info = Rebuild(
            Request(draft: "v1"),
            [new TaskSignal("UpdateDraft", Draft: "v2"), new TaskSignal("UpdateDraft", Draft: "v3")],
            result: null);

        Assert.Equal("v1", info.InitialWork);
        Assert.Equal("v3", info.FinalWork);
        Assert.False(info.IsCompleted);
    }

    [Fact]
    public void Rebuild_MergesMetadataInOrder()
    {
        var info = Rebuild(
            Request(metadata: new() { ["a"] = "start", ["b"] = "start" }),
            [
                new TaskSignal("UpdateMetadata", Metadata: new() { ["a"] = "first" }),
                new TaskSignal("UpdateMetadata", Metadata: new() { ["a"] = "second", ["c"] = "new" }),
                new TaskSignal("PerformAction", Action: new TaskActionRequest { Action = "reject", Metadata = new() { ["b"] = "action" } })
            ],
            result: null);

        Assert.Equal("second", info.Metadata!["a"]);
        Assert.Equal("action", info.Metadata["b"]);
        Assert.Equal("new", info.Metadata["c"]);
        Assert.Equal("reject", info.PerformedAction);
        Assert.True(info.IsCompleted);
    }

    [Fact]
    public void Rebuild_OldResultWithMissingFields_KeepsSignalValues()
    {
        var info = Rebuild(
            Request(),
            [new TaskSignal("PerformAction", Action: new TaskActionRequest { Action = "approve", Comment = "fine" })],
            new TaskWorkflowResult { FinalWork = "draft" });

        Assert.Equal("approve", info.PerformedAction);
        Assert.Equal("fine", info.Comment);
        Assert.True(info.IsCompleted);
    }

    [Fact]
    public void Rebuild_WithoutRequest_FallsBackToMemoAndDefaults()
    {
        var info = Rebuild(request: null, [], result: null, memoParticipantId: "memo-user");

        Assert.Equal(string.Empty, info.Title);
        Assert.Equal("memo-user", info.ParticipantId);
        Assert.Equal(["approve", "reject"], info.AvailableActions!);
    }

    [Fact]
    public void Payloads_FromTheDefaultConverter_DecodeIntoTheSignalTypes()
    {
        // The server sends PerformAction as an anonymous object; it must still read as TaskActionRequest.
        var converter = DataConverter.Default.PayloadConverter;
        var action = converter.ToValue<TaskActionRequest>(converter.ToPayload(new { Action = "approve", Comment = "c", Metadata = new Dictionary<string, object> { ["k"] = "v" } }));
        var request = converter.ToValue<TaskWorkflowRequest>(converter.ToPayload(Request()));

        Assert.Equal("approve", action.Action);
        Assert.Equal("c", action.Comment);
        Assert.Equal("v", ((JsonElement)action.Metadata!["k"]).GetString());
        Assert.Equal(TaskDescriptionType.Markdown, request.DescriptionType);
        Assert.Equal("draft", request.DraftWork);
    }

    [Fact]
    public void WorkerUnavailableException_NamesTheWorkflow()
    {
        var ex = new TaskWorkerUnavailableException("t:a:Task Workflow:x", new Exception("no poller"));

        Assert.Equal("t:a:Task Workflow:x", ex.WorkflowId);
        Assert.Contains("worker is not available", ex.Message);
    }
}
