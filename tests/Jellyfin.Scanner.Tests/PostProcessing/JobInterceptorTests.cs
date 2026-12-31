using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

public class JobInterceptorTests
{
    [Theory]
    [InlineData(true, PostProcessingJobOutcome.Completed)]
    [InlineData(false, PostProcessingJobOutcome.Skipped)]
    [InlineData(null, PostProcessingJobOutcome.Completed)]
    public async Task Job_RunsUnlessSkipped(bool? answer, PostProcessingJobOutcome expected)
    {
        await using var host = new QueueHost();
        var interceptor = new FakeInterceptor(answer);
        host.Interceptors.Add(interceptor);
        host.Start();
        var id = host.AddItem();
        await host.EnqueueAsync(id);

        await host.RunAsync();

        Assert.Equal(expected == PostProcessingJobOutcome.Completed ? 1 : 0, host.Handlers[0].Jobs.Count);
        Assert.Equal([(id, expected)], interceptor.Finished);
        Assert.Empty(host.GetStored());
    }

    // Fails if there is no answer.
    private sealed class FakeInterceptor(bool? answer) : IPostProcessingInterceptor
    {
        public string Name => "Fake";

        public int Order => 0;

        public List<(Guid ItemId, PostProcessingJobOutcome Outcome)> Finished { get; } = [];

        public ValueTask<bool> ShouldRunAsync(PostProcessingJob job, CancellationToken cancellationToken)
            => ValueTask.FromResult(answer ?? throw new InvalidOperationException());

        public ValueTask AfterRunAsync(PostProcessingJob job, PostProcessingJobOutcome outcome, CancellationToken cancellationToken)
        {
            Finished.Add((job.ItemId, outcome));
            return answer is null ? throw new InvalidOperationException() : ValueTask.CompletedTask;
        }
    }
}
