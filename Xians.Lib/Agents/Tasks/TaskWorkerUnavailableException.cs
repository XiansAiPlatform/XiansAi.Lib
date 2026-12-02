namespace Xians.Lib.Agents.Tasks;

/// <summary>
/// Thrown when a running task cannot be queried because no worker is polling its task queue,
/// for example after the agent version that started the task has been retired.
/// Closed tasks never raise this: they are read from workflow history instead.
/// </summary>
public sealed class TaskWorkerUnavailableException : InvalidOperationException
{
    public string WorkflowId { get; }

    public TaskWorkerUnavailableException(string workflowId, Exception innerException)
        : base(
            $"The task worker is not available for '{workflowId}'. The task is still running, but no worker " +
            "for its agent version is polling. Start the agent worker and try again.",
            innerException)
    {
        WorkflowId = workflowId;
    }
}
