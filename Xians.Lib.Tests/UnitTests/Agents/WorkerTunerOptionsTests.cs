using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Worker.Tuning;
using Xians.Lib.Agents.Core;
using Xians.Lib.Agents.Workflows.Models;

namespace Xians.Lib.Tests.UnitTests.Agents;

/// <summary>
/// Unit tests for <see cref="XiansWorkflow.BuildWorkerOptions"/>,
/// <see cref="XiansWorkflow.ResolveMaxCachedWorkflows"/>, and
/// <see cref="XiansWorkflow.DescribeConcurrency"/> covering Temporal <see cref="WorkerTuner"/>
/// wiring, fixed concurrency backward compatibility, mutual exclusivity, sticky cache behavior,
/// and startup summary formatting.
/// </summary>
public class WorkerTunerOptionsTests
{
    private const string TaskQueue = "tenant-1:my-agent:Supervisor Workflow";
    private const string AgentName = "my-agent";
    private const string WorkflowType = "my-agent:Supervisor Workflow";

    [Fact]
    public void BuildWorkerOptions_WithDefaults_PreservesLegacyFixedConcurrency()
    {
        var logger = new RecordingLogger();
        var options = new WorkflowOptions();

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Equal(TaskQueue, workerOptions.TaskQueue);
        Assert.Null(workerOptions.Tuner);
        Assert.Equal(100, workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Null(workerOptions.MaxConcurrentLocalActivities);
        Assert.Null(workerOptions.MaxConcurrentNexusTasks);
        Assert.Equal(500, workerOptions.MaxCachedWorkflows);
        Assert.Equal(TimeSpan.FromSeconds(30), workerOptions.GracefulShutdownTimeout);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void BuildWorkerOptions_WithoutTuner_AppliesMaxConcurrentAndMaxConcurrentActivities()
    {
        var logger = new RecordingLogger();
        var options = new WorkflowOptions
        {
            MaxConcurrent = 25,
            MaxConcurrentActivities = 12,
            MaxCachedWorkflows = 10,
            GracefulShutdownTimeout = TimeSpan.FromSeconds(45)
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Null(workerOptions.Tuner);
        Assert.Equal(25, workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Equal(12, workerOptions.MaxConcurrentActivities);
        Assert.Null(workerOptions.MaxConcurrentLocalActivities);
        Assert.Null(workerOptions.MaxConcurrentNexusTasks);
        // Without a tuner, positive sticky cache smaller than MaxConcurrent is floored at MaxConcurrent.
        Assert.Equal(25, workerOptions.MaxCachedWorkflows);
        Assert.Equal(TimeSpan.FromSeconds(45), workerOptions.GracefulShutdownTimeout);
        Assert.Empty(logger.Warnings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void BuildWorkerOptions_WithoutTuner_ThrowsForNonPositiveMaxConcurrentActivities(int invalidLimit)
    {
        var options = new WorkflowOptions
        {
            MaxConcurrentActivities = invalidLimit
        };

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            XiansWorkflow.BuildWorkerOptions(
                TaskQueue,
                options,
                workerVersioning: null,
                AgentName,
                WorkflowType,
                NullLoggerFactory.Instance,
                NullLogger.Instance));
    }

    [Fact]
    public void BuildWorkerOptions_WithResourceBasedTuner_SetsTunerAndLeavesAllMaxConcurrentNull()
    {
        var logger = new RecordingLogger();
        var tuner = WorkerTuner.CreateResourceBased(
            targetMemoryUsage: 0.75,
            targetCpuUsage: 0.80,
            workflowOptions: new ResourceBasedSlotSupplierOptions(
                MinimumSlots: 2,
                MaximumSlots: 50,
                RampThrottle: TimeSpan.FromMilliseconds(50)),
            activityOptions: new ResourceBasedSlotSupplierOptions(
                MinimumSlots: 2,
                MaximumSlots: 25,
                RampThrottle: TimeSpan.FromMilliseconds(50)));

        var options = new WorkflowOptions
        {
            MaxCachedWorkflows = 50,
            Tuner = tuner
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Same(tuner, workerOptions.Tuner);
        // Temporal throws ArgumentException if Tuner is combined with any MaxConcurrent* property.
        Assert.Null(workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Null(workerOptions.MaxConcurrentLocalActivities);
        Assert.Null(workerOptions.MaxConcurrentNexusTasks);
        // Must NOT be floored at the unused MaxConcurrent default (100).
        Assert.Equal(50, workerOptions.MaxCachedWorkflows);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void BuildWorkerOptions_WithCustomSlotSupplierTuner_SetsTunerAndLeavesAllMaxConcurrentNull()
    {
        var logger = new RecordingLogger();
        var customSupplier = new NoOpCustomSlotSupplier();
        var tuner = new WorkerTuner(
            workflowTaskSlotSupplier: customSupplier,
            activityTaskSlotSupplier: customSupplier,
            localActivitySlotSupplier: new FixedSizeSlotSupplier(10),
            nexusTaskSlotSupplier: new FixedSizeSlotSupplier(10));

        var options = new WorkflowOptions
        {
            MaxCachedWorkflows = 40,
            Tuner = tuner
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Same(tuner, workerOptions.Tuner);
        Assert.Same(customSupplier, workerOptions.Tuner!.WorkflowTaskSlotSupplier);
        Assert.Same(customSupplier, workerOptions.Tuner.ActivityTaskSlotSupplier);
        Assert.Null(workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Null(workerOptions.MaxConcurrentLocalActivities);
        Assert.Null(workerOptions.MaxConcurrentNexusTasks);
        Assert.Equal(40, workerOptions.MaxCachedWorkflows);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void BuildWorkerOptions_WithFixedSizeTuner_SetsTunerAndLeavesAllMaxConcurrentNull()
    {
        var logger = new RecordingLogger();
        var tuner = WorkerTuner.CreateFixedSize(
            workflowTaskSlots: 20,
            activityTaskSlots: 10,
            localActivitySlots: 10);

        var options = new WorkflowOptions { Tuner = tuner };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Same(tuner, workerOptions.Tuner);
        Assert.Null(workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Null(workerOptions.MaxConcurrentLocalActivities);
        Assert.Null(workerOptions.MaxConcurrentNexusTasks);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void BuildWorkerOptions_WithTunerAndExplicitMaxConcurrent_PrefersTunerAndLogsWarning()
    {
        var logger = new RecordingLogger();
        var tuner = WorkerTuner.CreateResourceBased(0.75, 0.80);
        var options = new WorkflowOptions
        {
            MaxConcurrent = 20,
            Tuner = tuner
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Same(tuner, workerOptions.Tuner);
        Assert.Null(workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Single(logger.Warnings);
        Assert.Contains("mutually exclusive", logger.Warnings[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildWorkerOptions_WithTunerAndMaxConcurrentActivities_PrefersTunerAndLogsWarning()
    {
        var logger = new RecordingLogger();
        var tuner = WorkerTuner.CreateResourceBased(0.75, 0.80);
        var options = new WorkflowOptions
        {
            MaxConcurrentActivities = 15,
            Tuner = tuner
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            workerVersioning: null,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            logger);

        Assert.Same(tuner, workerOptions.Tuner);
        Assert.Null(workerOptions.MaxConcurrentWorkflowTasks);
        Assert.Null(workerOptions.MaxConcurrentActivities);
        Assert.Single(logger.Warnings);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-10, 0)]
    [InlineData(30, 30)]
    [InlineData(500, 500)]
    public void ResolveMaxCachedWorkflows_WithTuner_DoesNotFloorAtMaxConcurrent(int configured, int expected)
    {
        var options = new WorkflowOptions
        {
            MaxCachedWorkflows = configured,
            Tuner = WorkerTuner.CreateResourceBased(0.75, 0.80)
        };

        Assert.Equal(expected, XiansWorkflow.ResolveMaxCachedWorkflows(options));
    }

    [Theory]
    [InlineData(0, 100, 0)]
    [InlineData(-5, 100, 0)]
    [InlineData(30, 100, 100)]
    [InlineData(250, 100, 250)]
    public void ResolveMaxCachedWorkflows_WithoutTuner_FloorsPositiveValuesAtMaxConcurrent(
        int configuredCache,
        int maxConcurrent,
        int expected)
    {
        var options = new WorkflowOptions
        {
            MaxCachedWorkflows = configuredCache,
            MaxConcurrent = maxConcurrent
        };

        Assert.Equal(expected, XiansWorkflow.ResolveMaxCachedWorkflows(options));
    }

    [Fact]
    public void DescribeConcurrency_FormatsFixedAndTunerConfigurations()
    {
        Assert.Equal("100", XiansWorkflow.DescribeConcurrency(new WorkflowOptions()));
        Assert.Equal(
            "20 (activities: 10)",
            XiansWorkflow.DescribeConcurrency(new WorkflowOptions { MaxConcurrent = 20, MaxConcurrentActivities = 10 }));
        Assert.Equal(
            "Tuner (ResourceBased: mem 75%, cpu 80%)",
            XiansWorkflow.DescribeConcurrency(new WorkflowOptions
            {
                Tuner = WorkerTuner.CreateResourceBased(0.75, 0.80)
            }));
        Assert.Equal(
            "Tuner (FixedSize: wf 20, act 10)",
            XiansWorkflow.DescribeConcurrency(new WorkflowOptions
            {
                Tuner = WorkerTuner.CreateFixedSize(20, 10, 10)
            }));

        var customTuner = new WorkerTuner(
            new NoOpCustomSlotSupplier(),
            new ResourceBasedSlotSupplier(
                new ResourceBasedSlotSupplierOptions(),
                new ResourceBasedTunerOptions(0.75, 0.80)),
            new FixedSizeSlotSupplier(5),
            new FixedSizeSlotSupplier(5));
        Assert.Equal(
            "Tuner (wf: NoOpCustomSlotSupplier, act: ResourceBased)",
            XiansWorkflow.DescribeConcurrency(new WorkflowOptions { Tuner = customTuner }));
    }

    [Fact]
    public void BuildWorkerOptions_ClampsNegativeGracefulShutdownAndAppliesVersioningAlongsideTuner()
    {
        var tuner = WorkerTuner.CreateResourceBased(0.70, 0.80);
        var options = new WorkflowOptions
        {
            Tuner = tuner,
            GracefulShutdownTimeout = TimeSpan.FromSeconds(-5)
        };
        var versioning = new WorkerVersioningOptions
        {
            Mode = WorkerVersioningMode.Enabled,
            DeploymentName = "agents/digital-employee",
            BuildId = "v1.2.3"
        };

        var workerOptions = XiansWorkflow.BuildWorkerOptions(
            TaskQueue,
            options,
            versioning,
            AgentName,
            WorkflowType,
            NullLoggerFactory.Instance,
            NullLogger.Instance);

        Assert.Same(tuner, workerOptions.Tuner);
        Assert.Equal(TimeSpan.Zero, workerOptions.GracefulShutdownTimeout);
        Assert.NotNull(workerOptions.DeploymentOptions);
        Assert.NotNull(workerOptions.DeploymentOptions!.Version);
        Assert.Equal("agents/digital-employee", workerOptions.DeploymentOptions.Version!.DeploymentName);
        Assert.Equal("v1.2.3", workerOptions.DeploymentOptions.Version.BuildId);
        Assert.True(workerOptions.DeploymentOptions.UseWorkerVersioning);
    }

    private sealed class NoOpCustomSlotSupplier : CustomSlotSupplier
    {
        public override Task<SlotPermit> ReserveSlotAsync(SlotReserveContext ctx, CancellationToken cancellationToken) =>
            Task.FromResult(new SlotPermit());

        public override SlotPermit? TryReserveSlot(SlotReserveContext ctx) => new SlotPermit();

        public override void MarkSlotUsed(SlotMarkUsedContext ctx)
        {
        }

        public override void ReleaseSlot(SlotReleaseContext ctx)
        {
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
