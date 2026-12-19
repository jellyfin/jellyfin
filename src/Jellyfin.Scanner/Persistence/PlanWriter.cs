using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Interception;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Writes plans, and lets the interceptors see each of them before and after that.
/// </summary>
internal sealed class PlanWriter
{
    private readonly IPersistenceExecutor _executor;
    private readonly InterceptorChain<IPersistenceInterceptor> _interceptors;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlanWriter"/> class.
    /// </summary>
    /// <param name="executor">The executor.</param>
    /// <param name="interceptors">The interceptors.</param>
    public PlanWriter(IPersistenceExecutor executor, InterceptorChain<IPersistenceInterceptor> interceptors)
    {
        _executor = executor;
        _interceptors = interceptors;
    }

    /// <summary>
    /// Writes a plan.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome.</returns>
    public async Task<PersistenceResult> WriteAsync(PersistencePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.IsEmpty)
        {
            plan = await _interceptors.ChangeAsync(plan, async (i, p) => await i.BeforeWriteAsync(p, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ?? plan;
        }

        var result = await _executor.ExecuteAsync(plan, cancellationToken).ConfigureAwait(false);
        if (result.Committed && !plan.IsEmpty)
        {
            await _interceptors.NotifyAsync(i => i.AfterCommitAsync(result, cancellationToken)).ConfigureAwait(false);
        }

        return result;
    }
}
