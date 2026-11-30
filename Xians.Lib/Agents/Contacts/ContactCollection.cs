using Xians.Lib.Agents.Core;
using Xians.Lib.Common.Infrastructure;

namespace Xians.Lib.Agents.Contacts;

/// <summary>
/// Reaches the notification contacts of the agent's tenant (Agent Studio → Contacts).
/// The tenant is always the one the agent is authenticated for (or, for a system-scoped agent,
/// the tenant of the current workflow/activity), so an agent can only email its own tenant's contacts.
/// Safe to call from Temporal workflows (HTTP is stubbed to <c>ContactActivities</c>)
/// and from activities (direct HTTP).
/// </summary>
/// <example>
/// <code>
/// var recipients = await agent.Contacts.SendEmailAsync(
///     "[Xians] Nightly import failed",
///     "The nightly import failed at 02:00 UTC. See the agent logs for details.");
/// </code>
/// </example>
public class ContactCollection
{
    private readonly ContactActivityExecutor _executor;

    internal ContactCollection(XiansAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var logger = Common.Infrastructure.LoggerFactory.CreateLogger<ContactActivityExecutor>();
        _executor = new ContactActivityExecutor(agent, logger);
    }

    /// <summary>
    /// Emails every contact of the tenant, one email each so recipients never see each other's addresses.
    /// </summary>
    /// <param name="subject">The email subject (one line; line breaks are replaced by the server).</param>
    /// <param name="body">The plain-text email body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many contacts were emailed (0 when the tenant has no contacts or no email server).</returns>
    /// <exception cref="ArgumentException">Thrown when the subject or body is empty.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the HTTP service is not configured (activity context).</exception>
    /// <exception cref="HttpRequestException">Thrown when the server rejects the request (activity context).</exception>
    /// <exception cref="Temporalio.Exceptions.ActivityFailureException">
    /// Thrown in a workflow when the request fails; a rejected request (4xx) is not retried, a server error (5xx) is.
    /// </exception>
    public Task<int> SendEmailAsync(string subject, string body, CancellationToken cancellationToken = default)
    {
        ValidationHelper.ValidateRequired(subject, nameof(subject));
        ValidationHelper.ValidateRequired(body, nameof(body));
        return _executor.SendEmailAsync(subject, body, cancellationToken);
    }
}
