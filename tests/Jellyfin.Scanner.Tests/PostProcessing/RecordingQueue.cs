using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// A queue that only keeps what it gets.
/// </summary>
internal sealed class RecordingQueue : IPostProcessingQueue
{
    public event EventHandler<PostProcessingProgressEventArgs>? ProgressChanged
    {
        add { }
        remove { }
    }

    public List<PostProcessingJob> Jobs { get; } = [];

    public PostProcessingProgress Progress => new();

    public ValueTask<int> EnqueueAsync(IReadOnlyCollection<PostProcessingJob> jobs, CancellationToken cancellationToken)
    {
        Jobs.AddRange(jobs);
        return ValueTask.FromResult(jobs.Count);
    }

    public ValueTask<int> GetPendingCountAsync(string? jobType, CancellationToken cancellationToken) => ValueTask.FromResult(Jobs.Count);
}
