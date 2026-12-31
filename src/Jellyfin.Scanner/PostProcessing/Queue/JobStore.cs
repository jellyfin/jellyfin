using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Stores the jobs.
/// </summary>
/// <remarks>
/// There is one worker, which knows what it is running. A job that is stored as running but that the worker does not know
/// was interrupted, for example by a crash, and can be claimed again.
/// </remarks>
internal sealed class JobStore : IDisposable
{
    private const int BatchSize = 500;

    // Counting reads all jobs, and reading them in the order of the index takes several times as long. So this must not look like its condition.
    private static readonly Expression<Func<PostProcessingJobEntity, bool>> _isUnfinished = j => j.State < PostProcessingJobState.Abandoned;

    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly TimeProvider _timeProvider;

    // Adding reads before it writes, so it must not run next to another change.
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="JobStore"/> class.
    /// </summary>
    /// <param name="dbProvider">Creates database contexts.</param>
    /// <param name="timeProvider">The clock.</param>
    public JobStore(IDbContextFactory<JellyfinDbContext> dbProvider, TimeProvider timeProvider)
    {
        _dbProvider = dbProvider;
        _timeProvider = timeProvider;
    }

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Adds jobs, or updates those that exist for the same item and type.
    /// </summary>
    /// <param name="jobs">The jobs.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of jobs that wait now: added ones, and existing ones that a job was added to. Not those of items
    /// that do not exist, nor those that wait for their backoff to end.</returns>
    public async Task<int> AddAsync(IReadOnlyCollection<PostProcessingJob> jobs, CancellationToken cancellationToken)
    {
        var waiting = new HashSet<(Guid ItemId, string JobType)>();
        foreach (var batch in jobs.Chunk(BatchSize))
        {
            await WriteAsync(context => AddAsync(context, batch, waiting, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return waiting.Count;
    }

    /// <summary>
    /// Finds the next job and marks it as running.
    /// </summary>
    /// <param name="filter">Which jobs can start.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The job, or <c>null</c> if there is none.</returns>
    public async Task<PostProcessingJobEntity?> ClaimAsync(JobFilter filter, CancellationToken cancellationToken)
    {
        PostProcessingJobEntity? job = null;
        await WriteAsync(
            async context =>
            {
                while (true)
                {
                    // The index with the order of the jobs has the same condition.
                    job = await GetReady(context, filter)
                        .Where(j => j.State != PostProcessingJobState.Abandoned)
                        .OrderByDescending(j => j.Priority)
                        .ThenBy(j => j.DateCreated)
                        .FirstOrDefaultAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (job is null)
                    {
                        return;
                    }

                    // Interrupted every time it ran. It may be what takes the server down.
                    var isAbandoned = job.Attempts >= JobBackoff.MaxAttempts;
                    if (isAbandoned)
                    {
                        job.State = PostProcessingJobState.Abandoned;
                        job.NotBefore = filter.Now + JobBackoff.AbandonedFor;
                    }
                    else
                    {
                        job.State = PostProcessingJobState.Running;
                        job.Attempts++;
                    }

                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    if (!isAbandoned)
                    {
                        return;
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
        return job;
    }

    /// <summary>
    /// Counts the jobs that could start.
    /// </summary>
    /// <param name="filter">Which jobs can start.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of jobs.</returns>
    public async Task<int> CountReadyAsync(JobFilter filter, CancellationToken cancellationToken)
    {
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await GetReady(context, filter).CountAsync(_isUnfinished, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Counts the jobs that have not finished.
    /// </summary>
    /// <param name="jobType">The job type, or <c>null</c> for all.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of jobs.</returns>
    public async Task<int> CountUnfinishedAsync(string? jobType, CancellationToken cancellationToken)
    {
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.PostProcessingJobs
                .Where(j => jobType == null || j.JobType == jobType)
                .CountAsync(_isUnfinished, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes a job that is done. If the file changed while the job ran, the job stays and runs again.
    /// </summary>
    /// <param name="jobId">The ID of the job.</param>
    /// <returns>A task.</returns>
    public Task CompleteAsync(Guid jobId)
        => WriteAsync(context => GetRunning(context, jobId).ExecuteDeleteAsync(CancellationToken.None), CancellationToken.None);

    /// <summary>
    /// Stores that a job failed and is to be tried again.
    /// </summary>
    /// <param name="jobId">The ID of the job.</param>
    /// <param name="notBefore">When to try again.</param>
    /// <returns>A task.</returns>
    public Task RetryAsync(Guid jobId, DateTime notBefore)
        => SetStateAsync(jobId, PostProcessingJobState.Failed, notBefore);

    /// <summary>
    /// Stores that a job failed and is not to be tried again.
    /// </summary>
    /// <param name="jobId">The ID of the job.</param>
    /// <param name="notBefore">From when on a backfill can ask for it again.</param>
    /// <returns>A task.</returns>
    public Task AbandonAsync(Guid jobId, DateTime notBefore)
        => SetStateAsync(jobId, PostProcessingJobState.Abandoned, notBefore);

    /// <summary>
    /// Puts back a job that was stopped. This does not count as an attempt.
    /// </summary>
    /// <param name="jobId">The ID of the job.</param>
    /// <returns>A task.</returns>
    public Task ReleaseAsync(Guid jobId)
        => WriteAsync(
            context => GetRunning(context, jobId).ExecuteUpdateAsync(
                s => s.SetProperty(j => j.State, PostProcessingJobState.Pending).SetProperty(j => j.Attempts, j => j.Attempts - 1),
                CancellationToken.None),
            CancellationToken.None);

    /// <summary>
    /// Removes the jobs that nothing can handle, for example because the plugin is gone.
    /// </summary>
    /// <param name="knownTypes">The job types that can be handled.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public Task DeleteUnknownTypesAsync(IReadOnlyCollection<string> knownTypes, CancellationToken cancellationToken)
        => WriteAsync(
            context => context.PostProcessingJobs.Where(j => !knownTypes.Contains(j.JobType)).ExecuteDeleteAsync(cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _writeLock.Dispose();

    private static IQueryable<PostProcessingJobEntity> GetReady(JellyfinDbContext context, JobFilter filter)
        => context.PostProcessingJobs
            .Where(j => (j.NotBefore == null || j.NotBefore <= filter.Now)
                && (filter.OpenTypes.Contains(j.JobType) || (j.IgnoresSchedule && filter.ClosedTypes.Contains(j.JobType)))
                && !filter.RunningIds.Contains(j.Id));

    private static IQueryable<PostProcessingJobEntity> GetRunning(JellyfinDbContext context, Guid jobId)
        => context.PostProcessingJobs.Where(j => j.Id.Equals(jobId) && j.State == PostProcessingJobState.Running);

    private Task SetStateAsync(Guid jobId, PostProcessingJobState state, DateTime notBefore)
        => WriteAsync(
            context => GetRunning(context, jobId).ExecuteUpdateAsync(
                s => s.SetProperty(j => j.State, state).SetProperty(j => j.NotBefore, notBefore),
                CancellationToken.None),
            CancellationToken.None);

    private async Task AddAsync(JellyfinDbContext context, PostProcessingJob[] jobs, HashSet<(Guid ItemId, string JobType)> waiting, CancellationToken cancellationToken)
    {
        var itemIds = jobs.Select(j => j.ItemId).Distinct().ToArray();
        var existingIds = await context.BaseItems
            .WhereOneOrMany(itemIds, i => i.Id)
            .Select(i => i.Id)
            .ToHashSetAsync(cancellationToken)
            .ConfigureAwait(false);
        var stored = await context.PostProcessingJobs
            .AsTracking()
            .WhereOneOrMany(itemIds, j => j.ItemId)
            .ToDictionaryAsync(j => (j.ItemId, j.JobType), cancellationToken)
            .ConfigureAwait(false);

        var now = Now;
        foreach (var job in jobs.Where(j => existingIds.Contains(j.ItemId)))
        {
            if (stored.TryGetValue((job.ItemId, job.JobType), out var entity))
            {
                if (Update(entity, job, now))
                {
                    waiting.Add((job.ItemId, job.JobType));
                }

                continue;
            }

            entity = new PostProcessingJobEntity
            {
                Id = Guid.NewGuid(),
                ItemId = job.ItemId,
                JobType = job.JobType,
                Priority = job.Priority,
                IgnoresSchedule = job.IgnoresSchedule,
                ReplaceExisting = job.ReplaceExisting,
                CorrelationId = job.CorrelationId,
                DateCreated = now
            };
            stored.Add((job.ItemId, job.JobType), entity);
            context.PostProcessingJobs.Add(entity);
            waiting.Add((job.ItemId, job.JobType));
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // Whether the job waits now. One that was given up waits for its backoff to end, unless the file is another one.
    private static bool Update(PostProcessingJobEntity entity, PostProcessingJob job, DateTime now)
    {
        if (job.CorrelationId is not null)
        {
            // The file is another one now. If the job is running, it has to run again.
            entity.CorrelationId = job.CorrelationId;
            Restart(entity);
        }
        else if (entity.State == PostProcessingJobState.Abandoned)
        {
            if (entity.NotBefore > now)
            {
                return false;
            }

            Restart(entity);
        }

        entity.Priority = Math.Max(entity.Priority, job.Priority);
        entity.IgnoresSchedule |= job.IgnoresSchedule;
        entity.ReplaceExisting |= job.ReplaceExisting;
        return true;
    }

    private static void Restart(PostProcessingJobEntity entity)
    {
        entity.State = PostProcessingJobState.Pending;
        entity.Attempts = 0;
        entity.NotBefore = null;
    }

    private async Task WriteAsync(Func<JellyfinDbContext, Task> write, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                await write(context).ConfigureAwait(false);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }
}
