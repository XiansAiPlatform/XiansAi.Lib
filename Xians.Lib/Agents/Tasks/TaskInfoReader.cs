using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Converters;
using Temporalio.Exceptions;
using Xians.Lib.Agents.Tasks.Models;
using Xians.Lib.Common;
using Xians.Lib.Temporal.Workflows;

namespace Xians.Lib.Agents.Tasks;

/// <summary>
/// Reads <see cref="TaskInfo"/> for a task workflow from outside a workflow.
/// Task workflows are pinned to the agent version that started them, and that version's worker
/// is removed after a release. A query needs a worker, so:
/// - closed tasks are rebuilt from workflow history, which Temporal serves without a worker;
/// - running tasks are queried with a short timeout, and a missing worker is reported as
///   <see cref="TaskWorkerUnavailableException"/> instead of hanging.
/// </summary>
internal static class TaskInfoReader
{
    /// <summary>
    /// How long a running task query waits for a worker.
    /// </summary>
    internal static readonly TimeSpan DefaultQueryTimeout = TimeSpan.FromSeconds(10);

    private static readonly string[] DefaultActions = ["approve", "reject"];

    public static async Task<TaskInfo> ReadAsync(WorkflowHandle handle, TimeSpan? queryTimeout = null)
    {
        var description = await handle.DescribeAsync();

        if (description.Status != WorkflowExecutionStatus.Running)
        {
            var participantId = description.Memo.TryGetValue(WorkflowConstants.Keys.UserId, out var userId)
                ? await userId.ToValueAsync<string?>()
                : null;
            return await ReadFromHistoryAsync(handle, participantId);
        }

        return await QueryAsync(handle, queryTimeout ?? DefaultQueryTimeout);
    }

    private static async Task<TaskInfo> QueryAsync(WorkflowHandle handle, TimeSpan timeout)
    {
        using var timeoutSource = new CancellationTokenSource(timeout);
        try
        {
            return await handle.QueryAsync<TaskInfo>(
                nameof(TaskWorkflow.GetTaskInfo),
                Array.Empty<object>(),
                new WorkflowQueryOptions
                {
                    Rpc = new RpcOptions { CancellationToken = timeoutSource.Token, Retry = false }
                });
        }
        catch (Exception ex) when (IsWorkerUnavailable(ex) || IsTimedOut(ex, timeoutSource.Token))
        {
            throw new TaskWorkerUnavailableException(handle.Id, ex);
        }
    }

    private static async Task<TaskInfo> ReadFromHistoryAsync(WorkflowHandle handle, string? memoParticipantId)
    {
        var converter = handle.Client.Options.DataConverter;
        var history = await handle.FetchHistoryAsync();

        TaskWorkflowRequest? request = null;
        TaskWorkflowResult? result = null;
        var signals = new List<TaskSignal>();

        foreach (var historyEvent in history.Events)
        {
            switch (historyEvent.EventType)
            {
                case EventType.WorkflowExecutionStarted:
                    request = await DecodeFirstAsync<TaskWorkflowRequest>(
                        converter, historyEvent.WorkflowExecutionStartedEventAttributes.Input);
                    break;
                case EventType.WorkflowExecutionSignaled:
                    var signal = historyEvent.WorkflowExecutionSignaledEventAttributes;
                    signals.Add(await DecodeSignalAsync(converter, signal.SignalName, signal.Input));
                    break;
                case EventType.WorkflowExecutionCompleted:
                    result = await DecodeFirstAsync<TaskWorkflowResult>(
                        converter, historyEvent.WorkflowExecutionCompletedEventAttributes.Result);
                    break;
            }
        }

        return Rebuild(request, signals, result, memoParticipantId);
    }

    /// <summary>
    /// A decoded signal. Only the field that matches <see cref="Name"/> is set.
    /// </summary>
    internal sealed record TaskSignal(
        string Name,
        string? Draft = null,
        Dictionary<string, object>? Metadata = null,
        TaskActionRequest? Action = null);

    /// <summary>
    /// Rebuilds task info with the same rules as <see cref="TaskWorkflow"/>: the start request sets
    /// the draft, metadata and actions; signals change them in order; the result, if any, wins.
    /// </summary>
    internal static TaskInfo Rebuild(
        TaskWorkflowRequest? request,
        IEnumerable<TaskSignal> signals,
        TaskWorkflowResult? result,
        string? memoParticipantId = null)
    {
        var initialWork = request?.DraftWork;
        var finalWork = request?.DraftWork;
        var metadata = Merge(null, request?.Metadata);
        string? performedAction = null;
        string? comment = null;
        var isCompleted = false;

        foreach (var signal in signals)
        {
            switch (signal.Name)
            {
                case nameof(TaskWorkflow.UpdateDraft) when signal.Draft != null:
                    finalWork = signal.Draft;
                    break;
                case nameof(TaskWorkflow.UpdateMetadata):
                    metadata = Merge(metadata, signal.Metadata);
                    break;
                case nameof(TaskWorkflow.PerformAction) when signal.Action != null:
                    performedAction = signal.Action.Action;
                    comment = signal.Action.Comment;
                    metadata = Merge(metadata, signal.Action.Metadata);
                    isCompleted = true;
                    break;
            }
        }

        var timedOut = false;
        if (result != null)
        {
            // Older results may lack fields; keep what the signals said in that case.
            initialWork = result.InitialWork ?? initialWork;
            finalWork = result.FinalWork ?? finalWork;
            performedAction = result.TimedOut ? result.PerformedAction : result.PerformedAction ?? performedAction;
            comment = result.TimedOut ? result.Comment : result.Comment ?? comment;
            metadata = result.Metadata ?? metadata;
            timedOut = result.TimedOut;
            isCompleted = result.Completed || (isCompleted && !timedOut);
        }

        return new TaskInfo
        {
            Title = request?.Title ?? string.Empty,
            Description = request?.Description ?? string.Empty,
            DescriptionType = request?.DescriptionType ?? TaskDescriptionType.String,
            InitialWork = initialWork,
            FinalWork = finalWork,
            IsCompleted = isCompleted,
            ParticipantId = request?.ParticipantId ?? memoParticipantId ?? string.Empty,
            Metadata = metadata,
            AvailableActions = request?.Actions is { Length: > 0 } actions ? actions : DefaultActions,
            PerformedAction = performedAction,
            Comment = comment,
            TimedOut = timedOut
        };
    }

    private static Dictionary<string, object>? Merge(Dictionary<string, object>? target, Dictionary<string, object>? values)
    {
        if (values == null || values.Count == 0)
        {
            return target;
        }

        target ??= new Dictionary<string, object>();
        foreach (var entry in values)
        {
            target[entry.Key] = entry.Value;
        }

        return target;
    }

    private static async Task<TaskSignal> DecodeSignalAsync(
        DataConverter converter,
        string name,
        Temporalio.Api.Common.V1.Payloads? input)
    {
        return name switch
        {
            nameof(TaskWorkflow.UpdateDraft) =>
                new TaskSignal(name, Draft: await DecodeFirstAsync<string>(converter, input)),
            nameof(TaskWorkflow.UpdateMetadata) =>
                new TaskSignal(name, Metadata: await DecodeFirstAsync<Dictionary<string, object>>(converter, input)),
            nameof(TaskWorkflow.PerformAction) =>
                new TaskSignal(name, Action: await DecodeFirstAsync<TaskActionRequest>(converter, input)),
            _ => new TaskSignal(name)
        };
    }

    private static async Task<T?> DecodeFirstAsync<T>(DataConverter converter, Temporalio.Api.Common.V1.Payloads? payloads)
        where T : class
    {
        var payload = payloads?.Payloads_.FirstOrDefault();
        if (payload == null)
        {
            return null;
        }

        try
        {
            return await converter.ToValueAsync<T?>(payload);
        }
        catch (Exception)
        {
            // A payload we cannot read (for example from an older shape) is treated as absent.
            return null;
        }
    }

    /// <summary>
    /// Temporal reports a missing poller as an <see cref="RpcException"/> whose message contains
    /// "no poller" or "worker may be down".
    /// </summary>
    private static bool IsWorkerUnavailable(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("no poller", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("worker may be down", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True only when the call was ended by our own timeout.
    /// </summary>
    private static bool IsTimedOut(Exception exception, CancellationToken timeoutToken)
    {
        if (!timeoutToken.IsCancellationRequested)
        {
            return false;
        }

        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is OperationCanceledException
                || current is RpcException { Code: RpcException.StatusCode.Cancelled })
            {
                return true;
            }
        }

        return false;
    }
}
