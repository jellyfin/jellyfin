using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Limits how many items one scan works on at once, together with all others.
/// </summary>
internal sealed class EnrichmentLimit : IDisposable
{
    private readonly SemaphoreSlim _shared;

    // A scan has no more items waiting than can run. Otherwise a small one, such as the refresh of a single movie, would have to wait
    // for everything that a large one has lined up before it.
    private readonly SemaphoreSlim _own;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentLimit"/> class.
    /// </summary>
    /// <param name="shared">The slots that all scans share.</param>
    /// <param name="max">The number of slots.</param>
    public EnrichmentLimit(SemaphoreSlim shared, int max)
    {
        _shared = shared;
        _own = new SemaphoreSlim(max, max);
    }

    /// <summary>
    /// Runs something as soon as there is a free slot.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="action">What to run. It must not wait for another slot itself.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result.</returns>
    public async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _own.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _shared.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // A provider can do all its work before it returns.
                return await Task.Run(action, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _shared.Release();
            }
        }
        finally
        {
            _own.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _own.Dispose();
}
