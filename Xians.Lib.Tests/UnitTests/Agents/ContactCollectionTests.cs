using System.Net;
using System.Net.Http.Json;
using Moq;
using Moq.Protected;
using Temporalio.Exceptions;
using Temporalio.Testing;
using Xians.Lib.Agents.Core;
using Xians.Lib.Common;
using Xians.Lib.Http;
using Xians.Lib.Temporal;
using Xians.Lib.Temporal.Workflows.Contacts;
using Xians.Lib.Temporal.Workflows.Contacts.Models;
using Xians.Lib.Tests.TestUtilities;
using Xunit;

namespace Xians.Lib.Tests.UnitTests.Agents;

/// <summary>
/// Unit tests for the contact SDK (<see cref="Xians.Lib.Agents.Contacts.ContactCollection"/>) and its
/// workflow stub (<see cref="ContactActivities"/>). Verifies the request, response parsing, tenant header
/// behavior for system-scoped agents, and which server errors are retried.
///
/// dotnet test --filter "FullyQualifiedName~ContactCollectionTests"
/// </summary>
[Collection("Sequential")]
public class ContactCollectionTests : IDisposable
{
    private const string AGENT_NAME = "test-agent";
    private const string TENANT_ID = "test-tenant";
    private const string SUBJECT = "[Xians] Nightly import failed";
    private const string BODY = "The nightly import failed.";

    private readonly Mock<HttpMessageHandler> _httpMessageHandler;
    private readonly HttpClient _httpClient;
    private readonly List<HttpResponseMessage> _responses = new();

    public ContactCollectionTests()
    {
        XiansContext.CleanupForTests();

        _httpMessageHandler = new Mock<HttpMessageHandler>();
        _httpClient = new HttpClient(_httpMessageHandler.Object)
        {
            BaseAddress = new Uri("http://localhost")
        };
    }

    public void Dispose()
    {
        foreach (var response in _responses)
        {
            response.Dispose();
        }
        _httpClient?.Dispose();
        XiansContext.CleanupForTests();
    }

    [Fact]
    public async Task SendEmailAsync_PostsSubjectAndBody_ReturnsRecipients()
    {
        var agent = CreateAgent(systemScoped: false);
        HttpRequestMessage? captured = null;
        string? capturedBody = null;
        SetupResponse(HttpStatusCode.OK, JsonContent.Create(new { recipients = 3 }),
            captureRequest: req => captured = req,
            captureBody: body => capturedBody = body);

        var recipients = await agent.Contacts.SendEmailAsync(SUBJECT, BODY);

        Assert.Equal(3, recipients);
        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured!.Method);
        Assert.Contains(WorkflowConstants.ApiEndpoints.ContactEmail, captured.RequestUri!.AbsoluteUri);
        Assert.NotNull(capturedBody);
        Assert.Contains($"\"subject\":\"{SUBJECT}\"", capturedBody);
        Assert.Contains($"\"body\":\"{BODY}\"", capturedBody);
    }

    [Theory]
    [InlineData("", BODY)]
    [InlineData(SUBJECT, "")]
    public async Task SendEmailAsync_MissingSubjectOrBody_ThrowsArgumentException(string subject, string body)
    {
        var agent = CreateAgent(systemScoped: false);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => agent.Contacts.SendEmailAsync(subject, body));
    }

    [Fact]
    public async Task SendEmailAsync_ServerRejects_ThrowsHttpRequestExceptionWithStatus()
    {
        var agent = CreateAgent(systemScoped: false);
        SetupResponse(HttpStatusCode.TooManyRequests, new StringContent("{\"error\":\"Rate limit exceeded\"}"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => agent.Contacts.SendEmailAsync(SUBJECT, BODY));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
    }

    [Fact]
    public async Task SystemScopedAgent_SendsActingTenantHeaderFromContext()
    {
        var agent = CreateAgent(systemScoped: true);
        HttpRequestMessage? captured = null;
        SetupResponse(HttpStatusCode.OK, JsonContent.Create(new { recipients = 1 }), captureRequest: req => captured = req);

        XiansContext.SetTenantId("acting-tenant");
        try
        {
            await agent.Contacts.SendEmailAsync(SUBJECT, BODY);
        }
        finally
        {
            XiansContext.ClearTenantId();
        }

        Assert.NotNull(captured);
        Assert.True(captured!.Headers.TryGetValues(WorkflowConstants.Headers.TenantId, out var values));
        Assert.Equal("acting-tenant", values!.Single());
    }

    [Fact]
    public async Task NonSystemScopedAgent_DoesNotSendTenantHeader()
    {
        var agent = CreateAgent(systemScoped: false);
        HttpRequestMessage? captured = null;
        SetupResponse(HttpStatusCode.OK, JsonContent.Create(new { recipients = 1 }), captureRequest: req => captured = req);

        await agent.Contacts.SendEmailAsync(SUBJECT, BODY);

        Assert.NotNull(captured);
        Assert.False(captured!.Headers.Contains(WorkflowConstants.Headers.TenantId));
    }

    // ---- Activity (workflow stub) ----

    [Fact]
    public async Task SendContactEmailActivity_Ok_ReturnsRecipients()
    {
        var agent = CreateAgent(systemScoped: false);
        SetupResponse(HttpStatusCode.OK, JsonContent.Create(new { recipients = 2 }));

        var recipients = await new ActivityEnvironment().RunAsync(() =>
            new ContactActivities(agent).SendContactEmailAsync(new ContactEmailActivityRequest { Subject = SUBJECT, Body = BODY }));

        Assert.Equal(2, recipients);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task SendContactEmailActivity_ClientError_IsNotRetried(HttpStatusCode status)
    {
        var agent = CreateAgent(systemScoped: false);
        SetupResponse(status, new StringContent(""));

        var ex = await Assert.ThrowsAsync<ApplicationFailureException>(() => new ActivityEnvironment().RunAsync(() =>
            new ContactActivities(agent).SendContactEmailAsync(new ContactEmailActivityRequest { Subject = SUBJECT, Body = BODY })));

        Assert.True(ex.NonRetryable);
    }

    [Fact]
    public async Task SendContactEmailActivity_ServerError_IsLeftToRetry()
    {
        var agent = CreateAgent(systemScoped: false);
        SetupResponse(HttpStatusCode.InternalServerError, new StringContent(""));

        await Assert.ThrowsAsync<HttpRequestException>(() => new ActivityEnvironment().RunAsync(() =>
            new ContactActivities(agent).SendContactEmailAsync(new ContactEmailActivityRequest { Subject = SUBJECT, Body = BODY })));
    }

    // ---- Helpers ----

    private void SetupResponse(
        HttpStatusCode statusCode,
        HttpContent content,
        Action<HttpRequestMessage>? captureRequest = null,
        Action<string>? captureBody = null)
    {
        // Disposed with the test (Dispose), together with its content.
        var response = new HttpResponseMessage(statusCode) { Content = content };
        _responses.Add(response);

        _httpMessageHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((req, ct) =>
            {
                captureRequest?.Invoke(req);
                if (captureBody != null && req.Content != null)
                {
                    captureBody(req.Content.ReadAsStringAsync(ct).GetAwaiter().GetResult());
                }
            })
            .ReturnsAsync(response);
    }

    private XiansAgent CreateAgent(bool systemScoped)
    {
        var mockHttpService = new Mock<IHttpClientService>();
        mockHttpService.Setup(x => x.Client).Returns(_httpClient);
        mockHttpService.Setup(x => x.GetHealthyClientAsync()).ReturnsAsync(_httpClient);

        var mockTemporalService = new Mock<ITemporalClientService>();
        mockTemporalService.Setup(x => x.IsConnectionHealthy()).Returns(true);

        var options = new XiansOptions
        {
            ApiKey = TestCertificateGenerator.GenerateTestCertificateBase64(TENANT_ID, "test-user"),
            ServerUrl = "http://localhost"
        };

        return new XiansAgent(
            AGENT_NAME,
            systemScoped,
            null, null, null, null, null, null, null,
            mockTemporalService.Object,
            mockHttpService.Object,
            options,
            null);
    }
}
