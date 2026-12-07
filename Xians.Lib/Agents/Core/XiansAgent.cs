using System.Net;
using Xians.Lib.Temporal;
using Xians.Lib.Agents.Knowledge;
using Xians.Lib.Agents.Workflows;
using Xians.Lib.Agents.Workflows.Models;
using Xians.Lib.Agents.Documents;
using Xians.Lib.Agents.Tasks;
using Xians.Lib.Agents.Metrics;
using Xians.Lib.Logging;
using Xians.Lib.Agents.Scheduling;
using Xians.Lib.Agents.Secrets;
using Xians.Lib.Agents.Webhooks;
using Xians.Lib.Agents.Contacts;
using Xians.Lib.Temporal.Workflows.Activations;

namespace Xians.Lib.Agents.Core;

/// <summary>
/// Represents a registered agent in the Xians platform.
/// </summary>
public class XiansAgent
{
    /// <summary>
    /// Gets the schedule collection for managing scheduled executions of this workflow.
    /// </summary>
    public ScheduleCollection Schedules { get; private set; }
        
    /// <summary>
    /// Gets the workflows collection for managing agent workflows.
    /// </summary>
    public WorkflowCollection Workflows { get; private set; }

    /// <summary>
    /// Gets the knowledge collection for managing agent knowledge.
    /// </summary>
    public KnowledgeCollection Knowledge { get; private set; }

    /// <summary>
    /// Gets the documents collection for managing agent documents.
    /// Documents are scoped to the agent and tenant.
    /// </summary>
    public DocumentCollection Documents { get; private set; }

    /// <summary>
    /// Gets the task collection for creating and managing human-in-the-loop tasks.
    /// </summary>
    public TaskCollection Tasks { get; private set; }

    /// <summary>
    /// Gets the metrics collection for tracking and reporting usage metrics.
    /// </summary>
    public MetricsCollection Metrics { get; private set; }

    /// <summary>
    /// Gets the Secret Vault collection for scoped CRUD of secrets (tenant/agent/user scope via builder).
    /// </summary>
    public SecretVaultCollection Secrets { get; private set; }

    /// <summary>
    /// Gets the webhook collection for managing this agent's builtin (inbound) webhooks
    /// (create, list, delete) for the current tenant. Agent and activation are resolved automatically.
    /// </summary>
    public WebhookCollection Webhooks { get; private set; }

    /// <summary>
    /// Gets the contact collection for reaching the notification contacts of the current tenant
    /// (Agent Studio → Contacts), e.g. emailing them when something fails.
    /// </summary>
    public ContactCollection Contacts { get; private set; }

    /// <summary>
    /// Gets the tenant-scoped accessor for inspecting other agents in the current tenant
    /// (existence and activation status). Use <c>agent.Tenant.Agent("Other")</c>.
    /// </summary>
    public TenantAgents Tenant { get; private set; }

    /// <summary>
    /// Gets the name of the agent.
    /// </summary>
    public string Name { get; private set; }

    /// <summary>
    /// Gets the version of the agent.
    /// </summary>
    public string? Version { get; private set; }

    /// <summary>
    /// Gets the description of the agent.
    /// </summary>
    public string? Description { get; private set; }

    /// <summary>
    /// Gets the summary of the agent.
    /// </summary>
    public string? Summary { get; private set; }

    /// <summary>
    /// Gets the author of the agent.
    /// </summary>
    public string? Author { get; private set; }

    /// <summary>
    /// Gets the category of the agent.
    /// </summary>
    public string? Category { get; private set; }

    /// <summary>
    /// Gets the suggested prompts for this agent.
    /// These prompts are sent to the server when the agent is uploaded.
    /// </summary>
    public IReadOnlyList<string>? Prompts { get; private set; }

    /// <summary>
    /// Gets whether the agent is system-scoped.
    /// </summary>
    public bool SystemScoped { get; private set; }

    internal ITemporalClientService? TemporalService { get; private set; }
    internal Http.IHttpClientService? HttpService { get; private set; }
    internal XiansOptions? Options { get; private set; }

    internal Common.Caching.CacheService? CacheService { get; private set; }
    
    /// <summary>
    /// Gets whether task workflows should be automatically enabled for this agent.
    /// </summary>
    public bool EnableTasksOnInitialization => _enableTasksOverride ?? Options?.EnableTasks ?? false;

    private readonly bool? _enableTasksOverride;

    internal XiansAgent(string name, bool systemScoped, string? description = null, string? summary = null, string? version = null, string? author = null, string? category = null,
        IReadOnlyList<string>? prompts = null, WorkflowDefinitionUploader? uploader = null, ITemporalClientService? temporalService = null, 
        Http.IHttpClientService? httpService = null, XiansOptions? options = null, 
        Common.Caching.CacheService? cacheService = null, bool? enableTasksOverride = null)
    {
        Name = Common.IdentifierSanitizer.SanitizeAndValidateAgentName(name, nameof(name));
        
        SystemScoped = systemScoped;
        Description = description;
        Summary = summary;
        Version = version;
        Author = author;
        Category = category;
        Prompts = prompts;
        TemporalService = temporalService;
        HttpService = httpService;
        Options = options;
        CacheService = cacheService;
        _enableTasksOverride = enableTasksOverride;
        Workflows = new WorkflowCollection(this, uploader);
        Knowledge = new KnowledgeCollection(this, httpService, cacheService);
        Documents = new DocumentCollection(this, httpService);
        Tasks = new TaskCollection(this);
        Metrics = new MetricsCollection(this);
        Schedules = new ScheduleCollection(this, TemporalService);
        Secrets = new SecretVaultCollection(this);
        Webhooks = new WebhookCollection(this);
        Contacts = new ContactCollection(this);
        Tenant = new TenantAgents(this);

        // Register this agent in the static context
        XiansContext.RegisterAgent(this);

        // In Local mode (unit tests), automatically set as CurrentAgent so XiansContext.CurrentAgent
        // works without explicit SetCurrentAgentForTests. Agent already has LocalKnowledgeProvider via options.
        if (options?.LocalMode == true)
        {
            XiansContext.SetCurrentAgentForTests(this);
        }
    }

    /// <summary>
    /// Gets a built-in workflow by name.
    /// If name is null, returns the unnamed built-in workflow.
    /// </summary>
    /// <param name="name">The name of the built-in workflow, or null for the unnamed workflow.</param>
    /// <returns>The built-in workflow or null if not found.</returns>
    public XiansWorkflow? GetBuiltInWorkflow(string? name = null) => Workflows.GetBuiltIn(name);

    /// <summary>
    /// Gets a custom workflow by its type.
    /// </summary>
    /// <typeparam name="T">The custom workflow type.</typeparam>
    /// <returns>The custom workflow or null if not found.</returns>
    public XiansWorkflow GetCustomWorkflow<T>() where T : class => Workflows.GetCustom<T>();

    /// <summary>
    /// Gets all workflows for this agent.
    /// </summary>
    /// <returns>A read-only list of workflows.</returns>
    public IReadOnlyList<XiansWorkflow> GetAllWorkflows() => Workflows.GetAll();

    /// <summary>
    /// Uploads all workflow definitions to the server without running the workflows.
    /// This is useful when you want to register the agent with the server before running workflows.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task UploadWorkflowDefinitionsAsync()
    {
        await Workflows.UploadAllDefinitionsAsync();
    }

    /// <summary>
    /// Initializes the agent with configured settings from registration.
    /// This includes automatically enabling tasks if specified during registration.
    /// </summary>
    /// <param name="options">Optional workflow options for task configuration.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task InitializeAsync(WorkflowOptions? options = null)
    {
        if (EnableTasksOnInitialization)
        {
            await Workflows.WithTasks(options);
        }
    }

    /// <summary>
    /// Deploys a system-scoped template agent to the current tenant.
    /// Creates replicas of the agent, its flow definitions, and associated knowledge.
    /// This method is primarily used in tests to deploy system-scoped agents before use.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">Thrown when HTTP service is not available or deployment fails.</exception>
    public async Task DeployAsync()
    {
        if (HttpService == null)
        {
            throw new InvalidOperationException("HTTP service is not available. Cannot deploy agent.");
        }

        var client = await HttpService.GetHealthyClientAsync();
        var deployRequest = new { agentName = Name };
        
        var response = await client.PostAsync(
            $"{Common.WorkflowConstants.ApiEndpoints.AgentDefinitions}/deploy-template",
            System.Net.Http.Json.JsonContent.Create(deployRequest, options: Common.UnicodeJson.SerializerOptions));

        // Treat 409 Conflict as idempotent success to avoid redeploy failures
        // when the template agent already exists in the tenant.
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return;
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorMessage = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"Failed to deploy agent '{Name}'. Status: {response.StatusCode}, Error: {errorMessage}");
        }
    }

    /// <summary>
    /// Deletes the agent and all associated resources (definitions, knowledge, schedules, documents, logs, etc.).
    /// Requires tenant admin or system admin role.
    /// </summary>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">Thrown when HTTP service is not available or deletion fails.</exception>
    public async Task DeleteAsync()
    {
        if (HttpService == null)
        {
            throw new InvalidOperationException("HTTP service is not available. Cannot delete agent.");
        }

        var client = await HttpService.GetHealthyClientAsync();
        var deleteUrl = $"{Common.WorkflowConstants.ApiEndpoints.AgentDefinitions}/agent?agentName={Uri.EscapeDataString(Name)}&systemScoped={SystemScoped}";
        
        var response = await client.DeleteAsync(deleteUrl);

        // Treat not-found responses as idempotent success since the desired
        // post-condition (agent absent) is already satisfied.
        if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.BadRequest)
        {
            var body = await response.Content.ReadAsStringAsync();
            if (body.Contains("Agent not found", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorMessage = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"Failed to delete agent '{Name}'. Status: {response.StatusCode}, Error: {errorMessage}");
        }
    }

    /// <summary>
    /// Checks whether this agent has an active activation of the given name in the current tenant.
    /// The activation name is resolved automatically from the current <see cref="XiansContext"/> when
    /// running inside a workflow/activity; pass it explicitly otherwise.
    /// Delegates to <see cref="TenantAgents.Agent(string)"/> for the shared cross-agent check path.
    /// </summary>
    /// <param name="activationName">Optional activation name. Defaults to the current activation from context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The activation status: <see cref="ActivationCheckStatus.Active"/>,
    /// <see cref="ActivationCheckStatus.NotFound"/>, or <see cref="ActivationCheckStatus.Deactivated"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the HTTP service is not available, no activation
    /// name can be resolved, or the server rejects the request (400).</exception>
    /// <exception cref="HttpRequestException">Thrown for transient/server errors so retry policies can apply.</exception>
    public async Task<ActivationCheckStatus> GetActivationStatusAsync(
        string? activationName = null,
        CancellationToken cancellationToken = default)
    {
        var resolvedActivation = activationName ?? XiansContext.SafeIdPostfix
            ?? throw new InvalidOperationException(
                "No activation name provided and none is available from the current context. " +
                "Call from within a workflow/activity, or pass an explicit activationName.");

        return await Tenant.Agent(Name).GetActivationStatusAsync(resolvedActivation, cancellationToken);
    }

    /// <summary>
    /// Returns true when this agent has an active activation of the given name in the current tenant.
    /// A missing or deactivated activation returns false. The activation name is resolved automatically
    /// from the current <see cref="XiansContext"/> when running inside a workflow/activity.
    /// <para>
    /// This only maps the "not found"/"deactivated" outcomes to false. Genuine errors still propagate:
    /// see the exceptions on <see cref="GetActivationStatusAsync"/> (e.g. <see cref="InvalidOperationException"/>
    /// for a missing HTTP service/unresolvable activation or a 400, and <see cref="HttpRequestException"/>
    /// for transient/server errors), so this is not a fully exception-free check.
    /// </para>
    /// </summary>
    /// <param name="activationName">Optional activation name. Defaults to the current activation from context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the activation exists and is active; otherwise false.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the HTTP service is unavailable, no activation
    /// name can be resolved, or the server rejects the request (400).</exception>
    /// <exception cref="HttpRequestException">Thrown for transient/server errors so retry policies can apply.</exception>
    public async Task<bool> ActivationExistsAsync(
        string? activationName = null,
        CancellationToken cancellationToken = default)
    {
        return await GetActivationStatusAsync(activationName, cancellationToken) == ActivationCheckStatus.Active;
    }

    /// <summary>
    /// Runs all registered workflows for this agent asynchronously.
    /// Automatically initializes tasks if EnableTasks is configured.
    /// </summary>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task RunAllAsync(CancellationToken cancellationToken = default)
    {
        // Initialize server logging if ServerLogLevel is set
        InitializeServerLoggingIfConfigured();

        // Initialize tasks if EnableTasks is configured
        await InitializeTasksIfConfiguredAsync();

        // Set up cancellation token if not provided
        IDisposable? sigTermRegistration = null;
        if (cancellationToken == CancellationToken.None)
        {
            var tokenSource = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                tokenSource.Cancel();
                eventArgs.Cancel = true;
            };
            // SIGTERM (container orchestrator stop) cancels the same token so workers drain
            // gracefully instead of being killed mid-task.
            sigTermRegistration = ShutdownSignals.RegisterSigTerm(tokenSource);
            cancellationToken = tokenSource.Token;
        }

        try
        {
            // Run all workflows
            await Workflows.RunAllAsync(cancellationToken);
        }
        finally
        {
            sigTermRegistration?.Dispose();
        }
    }

    /// <summary>
    /// Initializes server logging if ServerLogLevel is configured.
    /// </summary>
    private void InitializeServerLoggingIfConfigured()
    {
        // Check if server logging should be initialized
        if (Options?.ServerLogLevel.HasValue == true && 
            !LoggingServices.IsInitialized && 
            HttpService != null)
        {
            LoggingServices.Initialize(HttpService);
        }
    }

    /// <summary>
    /// Initializes task workflows if EnableTasks is configured.
    /// </summary>
    private async Task InitializeTasksIfConfiguredAsync()
    {
        if (EnableTasksOnInitialization)
        {
            await Workflows.WithTasks();
        }
    }
}
