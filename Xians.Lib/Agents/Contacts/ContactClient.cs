using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Xians.Lib.Agents.Core;
using Xians.Lib.Common;

namespace Xians.Lib.Agents.Contacts;

/// <summary>
/// HTTP client for the agent contact APIs.
/// Used directly from activities and by the workflow activity stub.
/// </summary>
internal sealed class ContactClient
{
    private readonly XiansAgent _agent;
    private readonly ILogger _logger;

    public ContactClient(XiansAgent agent)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _logger = Common.Infrastructure.LoggerFactory.CreateLogger<ContactClient>();
    }

    public async Task<int> SendEmailAsync(string subject, string body, CancellationToken cancellationToken = default)
    {
        EnsureHttpService();

        // Subject and body are left out of the logs: they can carry customer details.
        _logger.LogDebug("Emailing the tenant's contacts for agent '{AgentName}'", _agent.Name);

        var client = await _agent.HttpService!.GetHealthyClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, WorkflowConstants.ApiEndpoints.ContactEmail)
        {
            Content = JsonContent.Create(new ContactEmailBody { Subject = subject, Body = body })
        };
        AddTenantHeader(request);

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogError(
                "Contact email failed: StatusCode={StatusCode}, Body={Body}",
                response.StatusCode,
                error);
            throw new HttpRequestException($"Contact email failed. Status: {response.StatusCode}.", null, response.StatusCode);
        }

        var result = await response.Content.ReadFromJsonAsync<ContactEmailResult>(cancellationToken);
        return result?.Recipients ?? 0;
    }

    private void EnsureHttpService()
    {
        if (_agent.HttpService == null)
            throw new InvalidOperationException(
                "HTTP service is not configured. Emailing contacts requires a connection to the Xians server.");
    }

    private void AddTenantHeader(HttpRequestMessage request)
    {
        if (!_agent.SystemScoped)
            return;

        // Context only - the certificate tenant names this key's owner, not the tenant being acted on.
        var tenantId = XiansContext.TryResolveTenantId(_agent);
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            request.Headers.TryAddWithoutValidation(WorkflowConstants.Headers.TenantId, tenantId);
        }
    }

    private sealed class ContactEmailBody
    {
        [JsonPropertyName("subject")]
        public required string Subject { get; set; }

        [JsonPropertyName("body")]
        public required string Body { get; set; }
    }

    private sealed class ContactEmailResult
    {
        [JsonPropertyName("recipients")]
        public int Recipients { get; set; }
    }
}
