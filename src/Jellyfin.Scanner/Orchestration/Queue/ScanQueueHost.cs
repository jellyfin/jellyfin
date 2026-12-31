using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// Stops the scans when the server shuts down, while the database is still there.
/// </summary>
internal sealed class ScanQueueHost : IHostedService
{
    private readonly ScanQueue _queue;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanQueueHost"/> class.
    /// </summary>
    /// <param name="queue">The queue.</param>
    public ScanQueueHost(ScanQueue queue)
    {
        _queue = queue;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => _queue.StopAsync().WaitAsync(cancellationToken);
}
