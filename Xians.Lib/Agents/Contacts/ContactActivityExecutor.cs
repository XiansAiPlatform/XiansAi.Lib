using Microsoft.Extensions.Logging;
using Temporalio.Common;
using Temporalio.Workflows;
using Xians.Lib.Agents.Core;
using Xians.Lib.Temporal;
using Xians.Lib.Temporal.Workflows.Contacts;
using Xians.Lib.Temporal.Workflows.Contacts.Models;

namespace Xians.Lib.Agents.Contacts;

/// <summary>
/// Context-aware executor for contact SDK calls.
/// In a workflow the call is stubbed to <see cref="ContactActivities"/>;
/// in an activity it uses <see cref="ContactClient"/> HTTP directly.
/// </summary>
internal sealed class ContactActivityExecutor : ContextAwareActivityExecutor<ContactActivities, ContactClient>
{
    private readonly XiansAgent _agent;

    public ContactActivityExecutor(XiansAgent agent, ILogger logger)
        : base(logger)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
    }

    protected override ContactClient CreateService() => new(_agent);

    /// <summary>
    /// The server emails the contacts one at a time, so a tenant with many contacts or a slow mail server
    /// needs longer than the 30s default. A timed-out attempt is retried, and its contacts would get the email again.
    /// </summary>
    protected override ActivityOptions GetDefaultActivityOptions()
    {
        return new ActivityOptions
        {
            StartToCloseTimeout = TimeSpan.FromMinutes(2),
            RetryPolicy = new RetryPolicy
            {
                InitialInterval = TimeSpan.FromSeconds(1),
                MaximumInterval = TimeSpan.FromSeconds(10),
                BackoffCoefficient = 2,
                MaximumAttempts = 3
            }
        };
    }

    public Task<int> SendEmailAsync(string subject, string body, CancellationToken cancellationToken = default)
    {
        var request = new ContactEmailActivityRequest
        {
            Subject = subject,
            Body = body
        };

        return ExecuteAsync(
            act => act.SendContactEmailAsync(request),
            svc => svc.SendEmailAsync(request.Subject, request.Body, cancellationToken),
            operationName: "SendContactEmail");
    }
}
