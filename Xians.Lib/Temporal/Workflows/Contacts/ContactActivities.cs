using Microsoft.Extensions.Logging;
using Temporalio.Activities;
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
    public Task<int> SendContactEmailAsync(ContactEmailActivityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ActivityExecutionContext.Current.Logger.LogDebug("Emailing the tenant's contacts");
        return Client().SendEmailAsync(request.Subject, request.Body);
    }

    private ContactClient Client() => new(_owner);
}
