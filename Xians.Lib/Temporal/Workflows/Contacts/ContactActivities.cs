using Microsoft.Extensions.Logging;
using Temporalio.Activities;
using Temporalio.Exceptions;
using Xians.Lib.Agents.Contacts;
using Xians.Lib.Agents.Core;
using Xians.Lib.Temporal.Workflows.Contacts.Models;

namespace Xians.Lib.Temporal.Workflows.Contacts;

/// <summary>
/// System activities for reaching the tenant's contacts from within workflows.
/// Automatically registered with all workflows (workflows cannot make HTTP calls directly).
/// </summary>
public class ContactActivities
{
    private readonly XiansAgent _owner;

    /// <summary>
    /// Creates activities bound to the worker's agent (HTTP client and tenant-header behavior).
    /// </summary>
    public ContactActivities(XiansAgent owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    [Activity]
    public async Task<int> SendContactEmailAsync(ContactEmailActivityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ActivityExecutionContext.Current.Logger.LogDebug("Emailing the tenant's contacts");

        try
        {
            // Cancelled when the activity times out, so the server stops the emails it hasn't sent yet.
            return await Client().SendEmailAsync(request.Subject, request.Body, ActivityExecutionContext.Current.CancellationToken);
        }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode is >= 400 and < 500)
        {
            // Rejected request (bad input, rate limit) - retrying won't help and could repeat emails.
            throw new ApplicationFailureException(ex.Message, errorType: ex.GetType().Name, nonRetryable: true);
        }
        // 5xx and transient errors propagate and are retried per the activity's retry policy.
    }

    private ContactClient Client() => new(_owner);
}
