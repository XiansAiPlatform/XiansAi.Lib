using Microsoft.Extensions.Logging;
using Temporalio.Worker;
using Xians.Lib.Temporal.Workflows.Activations;
using Xians.Lib.Temporal.Workflows.Scheduling;
using Xians.Lib.Temporal.Workflows.Messaging;
using Xians.Lib.Temporal.Workflows.Knowledge;
using Xians.Lib.Temporal.Workflows.Documents;
using Xians.Lib.Temporal.Workflows.A2A;
using Xians.Lib.Temporal.Workflows.Tasks;
using Xians.Lib.Temporal.Workflows.Usage;
using Xians.Lib.Temporal.Workflows.Secrets;
using Xians.Lib.Temporal.Workflows.Webhooks;
using Xians.Lib.Temporal.Workflows.Contacts;

namespace Xians.Lib.Agents.Core;

/// <summary>
/// Handles registration of activities for Temporal workers.
/// Centralizes activity registration logic and provides a cleaner API.
/// </summary>
internal class ActivityRegistrar
{
    private readonly XiansAgent _agent;
    private readonly ILogger _logger;

    public ActivityRegistrar(XiansAgent agent, ILogger logger)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Registers all system activities (Schedule, Message, Knowledge, Document, A2A).
    /// </summary>
    public int RegisterSystemActivities(TemporalWorkerOptions workerOptions, string workflowType)
    {
        int registeredCount = 0;

        // Schedule activities (always available, no dependencies)
        registeredCount += TryRegisterActivity(
            workerOptions,
            workflowType,
            "ScheduleActivities",
            () => new ScheduleActivities(),
            typeof(ScheduleActivities));

        // A2A Signal/Query activities (always available, no dependencies)
        registeredCount += TryRegisterActivity(
            workerOptions,
            workflowType,
            "A2ASignalQueryActivities",
            () => new A2ASignalQueryActivities(),
            typeof(A2ASignalQueryActivities));

        // Usage tracking activities (always available, no dependencies)
        registeredCount += TryRegisterActivity(
            workerOptions,
            workflowType,
            "UsageActivities",
            () => new UsageActivities(),
            typeof(UsageActivities));

        // Task activities (requires Temporal client)
        if (_agent.TemporalService != null)
        {
            var client = _agent.TemporalService.GetClientAsync().GetAwaiter().GetResult();
            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "TaskActivities",
                () => new TaskActivities(client),
                typeof(TaskActivities));
        }

        // HTTP-dependent activities (or local mode activities)
        if (_agent.HttpService != null)
        {
            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "MessageActivities",
                () => new MessageActivities(_agent.HttpService.Client),
                typeof(MessageActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "KnowledgeActivities",
                () => new KnowledgeActivities(_agent.HttpService.Client, _agent.CacheService, _agent.Options),
                typeof(KnowledgeActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "DocumentActivities",
                () => new DocumentActivities(_agent.HttpService.Client),
                typeof(DocumentActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "ActivationActivities",
                () => new ActivationActivities(_agent),
                typeof(ActivationActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "SecretVaultActivities",
                () => new SecretVaultActivities(_agent),
                typeof(SecretVaultActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "WebhookActivities",
                () => new WebhookActivities(_agent),
                typeof(WebhookActivities));

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "ContactActivities",
                () => new ContactActivities(_agent),
                typeof(ContactActivities));
        }
        else if (_agent.Options?.LocalMode == true)
        {
            // In local mode, register activities without HTTP client
            _logger.LogInformation(
                "[LocalMode] Registering Knowledge activities for workflow '{WorkflowType}' without HTTP service",
                workflowType);

            registeredCount += TryRegisterActivity(
                workerOptions,
                workflowType,
                "KnowledgeActivities",
                () => new KnowledgeActivities(null, _agent.CacheService, _agent.Options),
                typeof(KnowledgeActivities));
        }
        else
        {
            _logger.LogWarning(
                "HTTP service not available for workflow '{WorkflowType}' - Message, Knowledge, Document, Activation, Secret Vault, Webhook, and Contact activities will not be registered",
                workflowType);
        }

        return registeredCount;
    }

    /// <summary>
    /// Registers user-provided activity instances.
    /// </summary>
    public int RegisterUserActivityInstances(
        TemporalWorkerOptions workerOptions,
        string workflowType,
        IEnumerable<object> activityInstances)
    {
        int registeredCount = 0;

        foreach (var activityInstance in activityInstances)
        {
            var activityType = activityInstance.GetType();
            if (TryRegisterActivity(
                workerOptions,
                workflowType,
                activityType.Name,
                () => activityInstance,
                activityType) > 0)
            {
                registeredCount++;
            }
        }

        return registeredCount;
    }

    /// <summary>
    /// Registers user-provided activity types (creates instances).
    /// </summary>
    public int RegisterUserActivityTypes(
        TemporalWorkerOptions workerOptions,
        string workflowType,
        IEnumerable<Type> activityTypes)
    {
        int registeredCount = 0;

        foreach (var activityType in activityTypes)
        {
            if (TryRegisterActivity(
                workerOptions,
                workflowType,
                activityType.Name,
                () => Activator.CreateInstance(activityType),
                activityType) > 0)
            {
                registeredCount++;
            }
        }

        return registeredCount;
    }

    /// <summary>
    /// Attempts to register a single activity with error handling.
    /// Returns 1 if successful, 0 if failed.
    /// </summary>
    private int TryRegisterActivity(
        TemporalWorkerOptions workerOptions,
        string workflowType,
        string activityName,
        Func<object?> activityFactory,
        Type activityType)
    {
        try
        {
            var instance = activityFactory();
            if (instance == null)
            {
                _logger.LogWarning(
                    "Failed to create instance of activity '{ActivityName}' for workflow '{WorkflowType}' - factory returned null",
                    activityName, workflowType);
                return 0;
            }

            workerOptions.AddAllActivities(activityType, instance);
            return 1;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not register activity '{ActivityName}' for workflow '{WorkflowType}'",
                activityName, workflowType);
            return 0;
        }
    }
}

