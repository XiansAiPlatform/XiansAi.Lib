using Microsoft.Extensions.Logging;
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
