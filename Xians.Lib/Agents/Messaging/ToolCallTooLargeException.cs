using System.Text.RegularExpressions;
using Temporalio.Exceptions;

namespace Xians.Lib.Agents.Messaging;

/// <summary>
/// Thrown when the platform rejects a tool-call record because its arguments and result together
/// exceed the size cap. Nothing was stored; trim the arguments or result and store the call again.
/// </summary>
/// <remarks>
/// Derives from <see cref="ApplicationFailureException"/> so it is non-retryable when thrown from an
/// activity, and is rebuilt as this type when it reaches workflow code, so the agent can catch it in
/// both places.
/// </remarks>
public class ToolCallTooLargeException : ApplicationFailureException
{
    public string CallId { get; }

    /// <summary>The cap the platform reported, in bytes, when it could be read from its message.</summary>
    public int? MaxBytes { get; }

    public ToolCallTooLargeException(string callId, string message, Exception? innerException = null)
        : base(message, innerException, errorType: nameof(ToolCallTooLargeException), nonRetryable: true,
            details: new object[] { callId })
    {
        CallId = callId;
        var match = Regex.Match(message, @"exceeds (\d+) bytes");
        MaxBytes = match.Success && int.TryParse(match.Groups[1].Value, out var max) ? max : null;
    }

    internal static ToolCallTooLargeException? FromFailure(ApplicationFailureException failure)
    {
        if (failure.ErrorType != nameof(ToolCallTooLargeException))
        {
            return null;
        }

        var callId = "unknown";
        try
        {
            if (failure.Details.Count > 0)
            {
                callId = failure.Details.ElementAt<string>(0);
            }
        }
        catch
        {
            // Details from an older or non-SDK producer; keep the message only.
        }

        return new ToolCallTooLargeException(callId, failure.Message, failure);
    }
}
