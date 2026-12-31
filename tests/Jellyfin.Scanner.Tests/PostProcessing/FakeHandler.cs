using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// A handler that does what a test tells it to.
/// </summary>
/// <param name="jobType">The job type.</param>
internal sealed class FakeHandler(string jobType) : IPostProcessingJobHandler
{
    private readonly ConcurrentQueue<PostProcessingJob> _jobs = [];

    public string JobType => jobType;

    public Func<PostProcessingJob, CancellationToken, Task<PostProcessingJobOutcome>> Handle { get; set; }
        = (_, _) => Task.FromResult(PostProcessingJobOutcome.Completed);

    /// <summary>
    /// Gets the jobs that were started.
    /// </summary>
    public IReadOnlyList<PostProcessingJob> Jobs => [.. _jobs];

    public async ValueTask<PostProcessingJobOutcome> HandleAsync(PostProcessingJob job, CancellationToken cancellationToken)
    {
        _jobs.Enqueue(job);
        return await Handle(job, cancellationToken);
    }
}
