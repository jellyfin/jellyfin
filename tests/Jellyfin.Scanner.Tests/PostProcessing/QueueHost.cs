using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Scanner.Interception;
using Jellyfin.Scanner.PostProcessing.Queue;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// Runs the queue on a database in memory, with a clock that the test moves.
/// </summary>
internal sealed class QueueHost : IAsyncDisposable
{
    /// <summary>
    /// A job type without a scheduled task, so its jobs run at any time.
    /// </summary>
    public const string AnyType = "Any";

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;
    private readonly Mock<ITaskManager> _taskManager = new();
    private readonly List<JobStore> _stores = [];
    private int _itemCount;

    public QueueHost(ManualClock? clock = null)
    {
        Clock = clock ?? new ManualClock(new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc));

        // Contexts are used at the same time, so each needs its own connection. The database lives as long as this one.
        var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(connectionString).AddInterceptors(new ClaimInterceptor(this), Queries).Options;
        using var context = CreateDbContext();
        context.Database.EnsureCreated();

        _taskManager.Setup(t => t.ScheduledTasks).Returns(() => Tasks);
        ApplicationHost.Setup(h => h.CoreStartupHasCompleted).Returns(true);
        Start();
    }

    public ManualClock Clock { get; }

    public ScannerOptions Options { get; } = new();

    public List<IScheduledTaskWorker> Tasks { get; } = [];

    public List<FakeHandler> Handlers { get; } = [new(AnyType)];

    public List<IPostProcessingInterceptor> Interceptors { get; } = [];

    public Mock<IServerApplicationHost> ApplicationHost { get; } = new();

    public Mock<ILibraryManager> LibraryManager { get; } = new();

    public Mock<ILibraryScanner> Scanner { get; } = new();

    /// <summary>
    /// Gets what was read from the database.
    /// </summary>
    public QueryCounter Queries { get; } = new();

    public IPostProcessingQueue Queue { get; private set; } = null!;

    public PostProcessingWorker Worker { get; private set; } = null!;

    /// <summary>
    /// Gets or sets what happens while the worker claims a job, before it starts it.
    /// </summary>
    public Action? OnClaim { get; set; }

    public JellyfinDbContext CreateDbContext() => new(
        _dbOptions,
        NullLogger<JellyfinDbContext>.Instance,
        new SqliteDatabaseProvider(Mock.Of<IApplicationPaths>(), NullLogger<SqliteDatabaseProvider>.Instance),
        new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));

    /// <summary>
    /// Creates the queue and the worker, with nothing but the database left from those before.
    /// </summary>
    public void Start()
    {
        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateDbContext);
        var configurationManager = new Mock<IConfigurationManager>();
        configurationManager.Setup(c => c.GetConfiguration("scanner")).Returns(Options);

        var store = new JobStore(factory.Object, Clock);
        _stores.Add(store);
        var schedule = new JobSchedule(_taskManager.Object, Clock);
        var signal = new JobSignal(Clock);
        var progress = new JobProgress();
        Queue = new PostProcessingQueue(store, schedule, signal, progress);
        Worker = new PostProcessingWorker(
            store,
            schedule,
            new JobRunner(Handlers, new InterceptorChain<IPostProcessingInterceptor>(Interceptors, NullLogger<InterceptorChain<IPostProcessingInterceptor>>.Instance), store, progress, Clock, NullLogger<JobRunner>.Instance),
            signal,
            progress,
            ApplicationHost.Object,
            Scanner.Object,
            configurationManager.Object,
            Clock,
            NullLogger<PostProcessingWorker>.Instance);
    }

    public void AddHandler(FakeHandler handler)
    {
        Handlers.Add(handler);
        Start();
    }

    /// <summary>
    /// Sets the triggers of the scheduled task of a job type.
    /// </summary>
    /// <param name="jobType">The job type.</param>
    /// <param name="triggers">The triggers.</param>
    public void SetTask(string jobType, params TaskTriggerInfo[] triggers)
    {
        var task = new Mock<IScheduledTaskWorker>();
        task.Setup(t => t.ScheduledTask).Returns(Mock.Of<IScheduledTask>(t => t.Key == JobSchedule.TaskKeys[jobType]));
        task.Setup(t => t.Triggers).Returns(triggers);
        Tasks.Add(task.Object);
    }

    public Guid AddItem()
    {
        using var context = CreateDbContext();
        var id = Guid.NewGuid();
        context.BaseItems.Add(new BaseItemEntity { Id = id, Type = "Item", Name = $"Item {++_itemCount}" });
        context.SaveChanges();
        return id;
    }

    public Task<int> EnqueueAsync(Guid itemId, string jobType = AnyType, int priority = 0, bool ignoresSchedule = false, Guid? scan = null, bool replaceExisting = false)
        => Queue.EnqueueAsync(
            [new PostProcessingJob { ItemId = itemId, JobType = jobType, Priority = priority, IgnoresSchedule = ignoresSchedule, CorrelationId = scan, ReplaceExisting = replaceExisting }],
            CancellationToken.None).AsTask();

    /// <summary>
    /// Runs what can run now, one round after the other, until nothing starts anymore.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task RunAsync()
    {
        int started;
        do
        {
            started = Handlers.Sum(h => h.Jobs.Count);
            await Worker.StartReadyJobsAsync(CancellationToken.None);
            await Worker.WaitForRunningJobsAsync();
        }
        while (Handlers.Sum(h => h.Jobs.Count) > started);
    }

    public IReadOnlyList<PostProcessingJobEntity> GetStored()
    {
        using var context = CreateDbContext();
        return context.PostProcessingJobs.AsNoTracking().ToList();
    }

    public async ValueTask DisposeAsync()
    {
        _stores.ForEach(s => s.Dispose());
        await _connection.DisposeAsync();
    }

    /// <summary>
    /// Lets a test act while the worker claims a job.
    /// </summary>
    private sealed class ClaimInterceptor(QueueHost host) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<PostProcessingJobEntity>().Any(e => e.State == EntityState.Modified && e.Entity.State == PostProcessingJobState.Running) == true)
            {
                host.OnClaim?.Invoke();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
