using System.Globalization;
using Microsoft.Extensions.Logging;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Extensions.OpenTelemetry;
using Temporalio.Worker;
using Temporalio.Worker.Tuning;
using Xians.Lib.Agents.Messaging;
using Xians.Lib.Agents.Workflows.Models;
using Xians.Lib.Common.MultiTenancy;
using Xians.Lib.Common;
using Xians.Lib.Temporal.Workflows;

namespace Xians.Lib.Agents.Core;

/// <summary>
/// Represents a workflow for handling agent interactions.
/// </summary>
public class XiansWorkflow
{
    private readonly XiansAgent _agent;
    private readonly bool _isBuiltIn;
    private readonly ILogger<XiansWorkflow> _logger;
    private readonly List<object> _activityInstances = new();
    private readonly List<Type> _activityTypes = new();
    private readonly Type? _workflowClassType;
    private string? _taskQueue;
    private readonly bool _activable;

    internal XiansWorkflow(XiansAgent agent, string workflowType, string? name, WorkflowOptions options, bool isBuiltIn, Type? workflowClassType = null)
    {
        if (agent == null)
            throw new ArgumentNullException(nameof(agent));
        
        if (string.IsNullOrWhiteSpace(workflowType))
            throw new ArgumentNullException(nameof(workflowType));

        workflowType = IdentifierSanitizer.SanitizeAndValidateWorkflowType(workflowType, nameof(workflowType));
        
        var expectedPrefix = agent.Name + ":";
        if (!workflowType.StartsWith(expectedPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Workflow type '{workflowType}' must start with agent name prefix '{expectedPrefix}'. " +
                $"Expected format: '{expectedPrefix}WorkflowName'",
                nameof(workflowType));
        }
        _agent = agent;
        WorkflowType = workflowType;
        Name = name;
        Options = options.Clone();
        Workers = Options.MaxConcurrent;
        _isBuiltIn = isBuiltIn;
        _workflowClassType = workflowClassType;
        _activable = options.Activable;
        _logger = Common.Infrastructure.LoggerFactory.CreateLogger<XiansWorkflow>();

        // Register workflow options for built-in workflows
        if (_isBuiltIn)
        {
            BuiltinWorkflow.RegisterWorkflowOptions(workflowType, Options);
        }

        // Initialize schedule collection if temporal service is available
        if (agent.TemporalService == null)
        {
            throw new InvalidOperationException("Temporal service is not configured. Cannot create schedules.");
        }

        // Register this workflow in XiansContext so it can be accessed via CurrentWorkflow
        XiansContext.RegisterWorkflow(workflowType, this);
    }

    /// <summary>
    /// Gets the workflow type identifier.
    /// </summary>
    public string WorkflowType { get; }

    /// <summary>
    /// Gets the optional workflow name.
    /// </summary>
    public string? Name { get; private set; }

    /// <summary>
    /// Gets the workflow options.
    /// </summary>
    public WorkflowOptions Options { get; }

    /// <summary>
    /// Gets the number of workers for this workflow (same as Options.MaxConcurrent).
    /// </summary>
    public int Workers { get; }

    /// <summary>
    /// Gets whether this workflow is activable.
    /// </summary>
    public bool Activable => _activable;

    /// <summary>
    /// Gets whether this workflow is a platform built-in (DefineBuiltIn / DefineSupervisor / DefineIntegrator).
    /// </summary>
    public bool IsBuiltIn => _isBuiltIn;

    /// <summary>
    /// Gets the task queue name for this workflow.
    /// Calculated lazily based on workflow type, agent settings, and tenant context.
    /// </summary>
    public string TaskQueue
    {
        get
        {
            if (_taskQueue == null)
            {
                var tenantId = GetTenantIdOrNull();
                _taskQueue = TenantContext.GetTaskQueueName(
                    WorkflowType,
                    _agent.SystemScoped,
                    tenantId);
            }
            return _taskQueue;
        }
    }

    /// <summary>
    /// Gets the workflow class type for custom workflows, or null for built-in workflows.
    /// </summary>
    internal Type? GetWorkflowClassType() => _workflowClassType;

    /// <summary>
    /// Adds an activity instance to the workflow.
    /// The activity will be registered with all workers for this workflow.
    /// </summary>
    /// <param name="activityInstance">The activity instance to register.</param>
    /// <returns>This workflow instance for method chaining.</returns>
    public XiansWorkflow AddActivity(object activityInstance)
    {
        if (activityInstance == null)
            throw new ArgumentNullException(nameof(activityInstance));

        _activityInstances.Add(activityInstance);
        _logger.LogDebug("Activity instance of type '{ActivityType}' added to workflow '{WorkflowType}'",
            activityInstance.GetType().Name, WorkflowType);
        
        return this;
    }

    /// <summary>
    /// Adds an activity type to the workflow.
    /// An instance will be created for each worker.
    /// </summary>
    /// <typeparam name="T">The activity type to register.</typeparam>
    /// <returns>This workflow instance for method chaining.</returns>
    public XiansWorkflow AddActivity<T>() where T : class
    {
        _activityTypes.Add(typeof(T));
        _logger.LogDebug("Activity type '{ActivityType}' added to workflow '{WorkflowType}'",
            typeof(T).Name, WorkflowType);
        
        return this;
    }

    /// <summary>
    /// Adds multiple activity instances to the workflow.
    /// </summary>
    /// <param name="activityInstances">The activity instances to register.</param>
    /// <returns>This workflow instance for method chaining.</returns>
    public XiansWorkflow AddActivities(params object[] activityInstances)
    {
        foreach (var activity in activityInstances)
        {
            AddActivity(activity);
        }
        return this;
    }

    /// <summary>
    /// Registers a handler for user chat messages.
    /// </summary>
    /// <param name="handler">The async handler to process user chat messages.</param>
    public void OnUserChatMessage(Func<UserMessageContext, Task> handler)
    {
        if (!_isBuiltIn)
        {
            throw new InvalidOperationException(
                "OnUserChatMessage is only supported for built-in workflows. Use custom workflow classes for custom workflows.");
        }

        var tenantId = GetTenantIdOrNull();

        BuiltinWorkflow.RegisterChatHandler(
            workflowType: WorkflowType,
            handler: handler,
            agentName: _agent.Name,
            tenantId: tenantId,
            systemScoped: _agent.SystemScoped
        );
        
        _logger.LogDebug(
            "Chat message handler registered for workflow '{WorkflowType}', Agent='{AgentName}', SystemScoped={SystemScoped}, TenantId={TenantId}",
            WorkflowType,
            _agent.Name,
            _agent.SystemScoped,
            tenantId ?? "(system)");
    }

    /// <summary>
    /// Registers a handler for user data messages.
    /// </summary>
    /// <param name="handler">The async handler to process user data messages.</param>
    public void OnUserDataMessage(Func<UserMessageContext, Task> handler)
    {
        if (!_isBuiltIn)
        {
            throw new InvalidOperationException(
                "OnUserDataMessage is only supported for built-in workflows. Use custom workflow classes for custom workflows.");
        }

        var tenantId = GetTenantIdOrNull();

        BuiltinWorkflow.RegisterDataHandler(
            workflowType: WorkflowType,
            handler: handler,
            agentName: _agent.Name,
            tenantId: tenantId,
            systemScoped: _agent.SystemScoped
        );
        
        _logger.LogDebug(
            "Data message handler registered for workflow '{WorkflowType}', Agent='{AgentName}', SystemScoped={SystemScoped}, TenantId={TenantId}",
            WorkflowType,
            _agent.Name,
            _agent.SystemScoped,
            tenantId ?? "(system)");
    }

    /// <summary>
    /// Registers a handler for file upload messages.
    /// Triggered when a File message is received (type="File") with Data containing the base64 encoded file(s).
    /// Access the uploaded files as typed objects via <c>context.Message.Files</c>, which decodes
    /// the multi-file format <c>{ files: [{ content, fileName, contentType, fileSize }, ...] }</c>,
    /// the single-file object format, and raw base64 string payloads.
    /// The raw payload remains available via <c>context.Message.Data</c>.
    /// </summary>
    /// <param name="handler">The async handler to process file uploads. Access the files via context.Message.Files.</param>
    public void OnFileUpload(Func<UserMessageContext, Task> handler)
    {
        if (!_isBuiltIn)
        {
            throw new InvalidOperationException(
                "OnFileUpload is only supported for built-in workflows. Use custom workflow classes for custom workflows.");
        }

        var tenantId = GetTenantIdOrNull();

        BuiltinWorkflow.RegisterFileUploadHandler(
            workflowType: WorkflowType,
            handler: handler,
            agentName: _agent.Name,
            tenantId: tenantId,
            systemScoped: _agent.SystemScoped
        );

        _logger.LogDebug(
            "File upload handler registered for workflow '{WorkflowType}', Agent='{AgentName}', SystemScoped={SystemScoped}, TenantId={TenantId}",
            WorkflowType,
            _agent.Name,
            _agent.SystemScoped,
            tenantId ?? "(system)");
    }

    /// <summary>
    /// Registers a handler for webhook messages.
    /// </summary>
    /// <param name="handler">The async handler to process webhook messages.</param>
    public void OnWebhook(Func<WebhookContext, Task> handler)
    {
        if (!_isBuiltIn)
        {
            throw new InvalidOperationException(
                "OnWebhook is only supported for built-in workflows. Use custom workflow classes for custom workflows.");
        }

        var tenantId = GetTenantIdOrNull();

        BuiltinWorkflow.RegisterWebhookHandler(
            workflowType: WorkflowType,
            handler: handler,
            agentName: _agent.Name,
            tenantId: tenantId,
            systemScoped: _agent.SystemScoped
        );
        
        _logger.LogDebug(
            "Webhook handler registered for workflow '{WorkflowType}', Agent='{AgentName}', SystemScoped={SystemScoped}, TenantId={TenantId}",
            WorkflowType,
            _agent.Name,
            _agent.SystemScoped,
            tenantId ?? "(system)");
    }

    /// <summary>
    /// Registers a synchronous handler for webhook messages.
    /// </summary>
    /// <param name="handler">The synchronous handler to process webhook messages.</param>
    public void OnWebhook(Action<WebhookContext> handler)
    {
        // Wrap the synchronous handler in an async lambda
        OnWebhook(context =>
        {
            handler(context);
            return Task.CompletedTask;
        });
    }


    /// <summary>
    /// Runs the workflow asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for stopping the workflow.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_agent.TemporalService == null)
        {
            throw new InvalidOperationException("Temporal service is not configured. Cannot run workflows.");
        }

        // Get Temporal client
        var client = await _agent.TemporalService.GetClientAsync();

        // Get task queue name (calculated lazily via property)
        var taskQueue = TaskQueue;

        // Build Temporal worker options (tuner or fixed concurrency, sticky cache, versioning, interceptors)
        var workerOptions = BuildWorkerOptions(
            taskQueue: taskQueue,
            options: Options,
            workerVersioning: _agent.Options?.WorkerVersioning,
            agentName: _agent.Name,
            workflowType: WorkflowType,
            workerLoggerFactory: Xians.Lib.Common.Infrastructure.LoggerFactory.CreateLoggerFactoryWithApiLogging(enableApiLogging: true),
            logger: _logger);

        // Initialize registrars
        var workflowRegistrar = new WorkflowRegistrar(_logger);
        var activityRegistrar = new ActivityRegistrar(_agent, _logger);

        // Register workflow and activities
        int totalActivityCount = 0;

        if (_isBuiltIn)
        {
            workflowRegistrar.RegisterBuiltInWorkflow(workerOptions, WorkflowType, _workflowClassType!);
            totalActivityCount = activityRegistrar.RegisterSystemActivities(workerOptions, WorkflowType);
        }
        else
        {
            workflowRegistrar.RegisterCustomWorkflow(workerOptions, WorkflowType, _workflowClassType!);

            // Register user activities first
            totalActivityCount += activityRegistrar.RegisterUserActivityInstances(
                workerOptions, WorkflowType, _activityInstances);
            totalActivityCount += activityRegistrar.RegisterUserActivityTypes(
                workerOptions, WorkflowType, _activityTypes);

            // Then register system activities (always available)
            totalActivityCount += activityRegistrar.RegisterSystemActivities(workerOptions, WorkflowType);
        }

        // Create a single worker with configured concurrency or worker tuner
        // This is the recommended Temporal pattern and avoids worker registry warnings
        var worker = new TemporalWorker(client, workerOptions);

        try
        {
            if (Options.Tuner != null)
            {
                _logger.LogDebug(
                    "✓ Worker listening on queue '{TaskQueue}' (tuner: {Tuner}, sticky cache: {MaxCachedWorkflows})",
                    taskQueue, DescribeConcurrency(Options), workerOptions.MaxCachedWorkflows);
            }
            else
            {
                _logger.LogDebug(
                    "✓ Worker listening on queue '{TaskQueue}' (max concurrent: {MaxConcurrent}, sticky cache: {MaxCachedWorkflows})",
                    taskQueue, DescribeConcurrency(Options), workerOptions.MaxCachedWorkflows);
            }

            // Run the worker until cancellation
            await worker.ExecuteAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown - no need to log
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Worker for '{WorkflowType}' encountered an error", WorkflowType);
            throw;
        }
        finally
        {
            // Dispose worker
            try
            {
                worker?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error disposing worker for '{WorkflowType}'", WorkflowType);
            }
        }
    }

    /// <summary>
    /// Resolves the sticky workflow cache size for a worker.
    /// Zero and negative values disable sticky execution (<c>0</c>).
    /// When <see cref="WorkflowOptions.Tuner"/> is not set, positive values are floored at
    /// <see cref="WorkflowOptions.MaxConcurrent"/> to prevent cache thrashing. When a tuner is set,
    /// positive values are passed through unchanged so tight container limits are not silently raised
    /// to the unused <see cref="WorkflowOptions.MaxConcurrent"/> default.
    /// </summary>
    internal static int ResolveMaxCachedWorkflows(WorkflowOptions options)
    {
        if (options.MaxCachedWorkflows <= 0)
        {
            return 0;
        }

        return options.Tuner != null
            ? options.MaxCachedWorkflows
            : Math.Max(options.MaxCachedWorkflows, options.MaxConcurrent);
    }

    /// <summary>
    /// Builds the <see cref="TemporalWorkerOptions"/> for a workflow worker.
    /// Kept internal and static so concurrency, tuner, sticky cache, shutdown timeout, and versioning
    /// wiring can be unit-tested directly via <c>InternalsVisibleTo("Xians.Lib.Tests")</c>.
    /// </summary>
    internal static TemporalWorkerOptions BuildWorkerOptions(
        string taskQueue,
        WorkflowOptions options,
        WorkerVersioningOptions? workerVersioning,
        string agentName,
        string workflowType,
        ILoggerFactory workerLoggerFactory,
        ILogger logger)
    {
        // Sticky cache size. Left unset, Temporal applies its own default of 10,000 executions per worker,
        // and an agent process runs one worker per defined workflow — so a handful of definitions can retain
        // tens of thousands of executions, mostly in native memory the GC cannot reclaim and a heap dump does
        // not show. Eviction is LRU by count with no TTL, so the cache never gives memory back on its own.
        //
        // Zero is passed through untouched: Temporal treats it as "disable sticky execution entirely", which
        // is a legitimate choice for a worker whose executions are numerous and mostly idle — nothing is
        // retained, at the cost of replaying history on every workflow task. Without a tuner, any positive
        // value is floored at the concurrent task count so a non-zero cache smaller than the number of tasks
        // in flight does not thrash. With a tuner, positive values pass through unchanged.
        var maxCachedWorkflows = ResolveMaxCachedWorkflows(options);

        var workerOptions = new TemporalWorkerOptions(taskQueue: taskQueue)
        {
            MaxCachedWorkflows = maxCachedWorkflows,
            // On shutdown, let running activities finish first.
            GracefulShutdownTimeout = options.GracefulShutdownTimeout < TimeSpan.Zero
                ? TimeSpan.Zero
                : options.GracefulShutdownTimeout,
            LoggerFactory = workerLoggerFactory,
            // Automatically propagate OpenTelemetry trace context into workflows and activities.
            // No-op when no TracerProvider is configured (safe to keep always enabled).
            Interceptors = [new TracingInterceptor(), new Xians.Lib.Temporal.InitiatedByInterceptor()],
            // Treat nondeterminism errors as workflow failures (instead of retrying the task forever).
            // This terminates the stuck run so the next SignalWithStart creates a fresh execution.
            // Activation exceptions are rethrown as typed .NET exceptions by SubWorkflowService
            // inside workflows; registering them here makes them fail the workflow execution
            // when uncaught, rather than suspending the workflow via task retries.
            WorkflowFailureExceptionTypes =
            [
                typeof(WorkflowNondeterminismException),
                typeof(Workflows.ActivationNotFoundException),
                typeof(Workflows.ActivationDeactivatedException)
            ]
        };

        // Temporal's TemporalWorkerOptions.Tuner is mutually exclusive with MaxConcurrentWorkflowTasks,
        // MaxConcurrentActivities, MaxConcurrentLocalActivities, and MaxConcurrentNexusTasks.
        if (options.Tuner != null)
        {
            if (options.IsMaxConcurrentExplicitlySet || options.MaxConcurrentActivities.HasValue)
            {
                logger.LogWarning(
                    "Workflow '{WorkflowType}' specifies both Tuner and fixed concurrency limits " +
                    "(MaxConcurrent / MaxConcurrentActivities). Temporal's WorkerTuner is mutually " +
                    "exclusive with fixed limits; Tuner will be used and fixed limits will be ignored.",
                    workflowType);
            }

            workerOptions.Tuner = options.Tuner;
        }
        else
        {
            workerOptions.MaxConcurrentWorkflowTasks = options.MaxConcurrent;

            if (options.MaxConcurrentActivities is int maxActivities)
            {
                if (maxActivities < 1)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(options.MaxConcurrentActivities),
                        maxActivities,
                        "MaxConcurrentActivities must be at least 1.");
                }

                workerOptions.MaxConcurrentActivities = maxActivities;
            }
        }

        // Opt-in Temporal Worker Deployment Versioning.
        // When enabled, tag this worker with a Worker Deployment Version so Temporal routes tasks to
        // compatible workers and new builds roll out without breaking in-flight (Pinned) executions.
        // When the resolver returns null, DeploymentOptions is left untouched — the worker is exactly
        // today's unversioned worker.
        var versioning = WorkerVersioningResolver.Resolve(workerVersioning, agentName);
        if (versioning != null)
        {
            workerOptions.DeploymentOptions = new WorkerDeploymentOptions(
                new WorkerDeploymentVersion(versioning.DeploymentName, versioning.BuildId),
                useWorkerVersioning: true)
            {
                DefaultVersioningBehavior = versioning.DefaultBehavior
            };

            logger.LogInformation(
                "Worker versioning enabled for '{WorkflowType}': deployment '{DeploymentName}', build '{BuildId}', " +
                "default behavior {Behavior} (queue '{TaskQueue}')",
                workflowType, versioning.DeploymentName, versioning.BuildId,
                workerOptions.DeploymentOptions.DefaultVersioningBehavior, taskQueue);
        }

        return workerOptions;
    }

    /// <summary>
    /// Formats a concise human-readable description of a workflow's concurrency or worker tuner configuration
    /// for startup summaries and debug logs.
    /// </summary>
    internal static string DescribeConcurrency(WorkflowOptions options)
    {
        if (options.Tuner == null)
        {
            return options.MaxConcurrentActivities is int maxActivities
                ? string.Create(CultureInfo.InvariantCulture, $"{options.MaxConcurrent} (activities: {maxActivities})")
                : options.MaxConcurrent.ToString(CultureInfo.InvariantCulture);
        }

        var tuner = options.Tuner;
        if (tuner.WorkflowTaskSlotSupplier is ResourceBasedSlotSupplier wfRb
            && tuner.ActivityTaskSlotSupplier is ResourceBasedSlotSupplier
            && tuner.LocalActivitySlotSupplier is ResourceBasedSlotSupplier
            && tuner.NexusTaskSlotSupplier is ResourceBasedSlotSupplier)
        {
            var memPct = Math.Round(wfRb.TunerOptions.TargetMemoryUsage * 100, MidpointRounding.AwayFromZero);
            var cpuPct = Math.Round(wfRb.TunerOptions.TargetCpuUsage * 100, MidpointRounding.AwayFromZero);
            return string.Create(CultureInfo.InvariantCulture, $"Tuner (ResourceBased: mem {memPct:0}%, cpu {cpuPct:0}%)");
        }

        if (tuner.WorkflowTaskSlotSupplier is FixedSizeSlotSupplier wfFixed
            && tuner.ActivityTaskSlotSupplier is FixedSizeSlotSupplier actFixed
            && tuner.LocalActivitySlotSupplier is FixedSizeSlotSupplier
            && tuner.NexusTaskSlotSupplier is FixedSizeSlotSupplier)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Tuner (FixedSize: wf {wfFixed.SlotCount}, act {actFixed.SlotCount})");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"Tuner (wf: {DescribeSlotSupplier(tuner.WorkflowTaskSlotSupplier)}, act: {DescribeSlotSupplier(tuner.ActivityTaskSlotSupplier)})");
    }

    private static string DescribeSlotSupplier(SlotSupplier? supplier) => supplier switch
    {
        null => "None",
        ResourceBasedSlotSupplier => "ResourceBased",
        FixedSizeSlotSupplier fixedSupplier => string.Create(CultureInfo.InvariantCulture, $"Fixed({fixedSupplier.SlotCount})"),
        CustomSlotSupplier customSupplier => customSupplier.GetType().Name,
        _ => supplier.GetType().Name
    };

    /// <summary>
    /// Gets the tenant ID for non-system-scoped agents, or null for system-scoped agents.
    /// </summary>
    private string? GetTenantIdOrNull()
    {
        if (_agent.SystemScoped)
        {
            return null;
        }

        return _agent.Options?.CertificateTenantId ?? 
            throw new InvalidOperationException(
                "XiansOptions is not configured properly. Cannot determine TenantId for non-system-scoped agent.");
    }

}

