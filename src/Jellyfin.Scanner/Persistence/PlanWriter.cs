using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Interception;
using Jellyfin.Scanner.Persistence.UserData;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Writes plans, and lets the interceptors see each of them before and after that.
/// </summary>
internal sealed class PlanWriter
{
    private readonly IPersistenceExecutor _executor;
    private readonly InterceptorChain<IPersistenceInterceptor> _interceptors;
    private readonly ILogger<PlanWriter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlanWriter"/> class.
    /// </summary>
    /// <param name="executor">The executor.</param>
    /// <param name="interceptors">The interceptors.</param>
    /// <param name="logger">The logger.</param>
    public PlanWriter(IPersistenceExecutor executor, InterceptorChain<IPersistenceInterceptor> interceptors, ILogger<PlanWriter> logger)
    {
        _executor = executor;
        _interceptors = interceptors;
        _logger = logger;
    }

    /// <summary>
    /// Writes a plan.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="scope">The cache of the scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome.</returns>
    public async Task<PersistenceResult> WriteAsync(PersistencePlan plan, FileScanScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var result = await ExecuteAsync(plan, scope, cancellationToken).ConfigureAwait(false);

        // Stored by now, or not at all.
        scope.ReleaseItems(GetFolders(plan).Concat(GetFolders(result.Plan)).Select(f => f.Id));
        if (result.Committed && !result.Plan.IsEmpty)
        {
            await _interceptors.NotifyAsync(i => i.AfterCommitAsync(result, cancellationToken)).ConfigureAwait(false);
        }

        return result;
    }

    private static IEnumerable<Folder> GetFolders(PersistencePlan plan)
        => plan.Operations.Where(o => o.Kind != PersistenceOperationKind.Delete).Select(o => o.Item).OfType<Folder>();

    private async Task<PersistenceResult> ExecuteAsync(PersistencePlan plan, FileScanScope scope, CancellationToken cancellationToken)
    {
        if (!plan.IsEmpty)
        {
            // The items can need each other: the keys of an episode contain those of its series. By now they have their final IDs.
            scope.AddItems(GetFolders(plan));
            using var connection = scope.Connect();
            plan = await _interceptors.ChangeAsync(plan, async (i, p) => await i.BeforeWriteAsync(p, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ?? plan;
            try
            {
                scope.AddItems(GetFolders(plan));
                plan = UserDataKeyReader.AddKeys(plan);
            }
#pragma warning disable CA1031 // The keys are up to the items, and a broken one must not stop the scan.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _logger.LogError(ex, "Nothing was saved for {Container} in library {LibraryId}", plan.SubtreeRoot, plan.LibraryId);
                return new PersistenceResult { Plan = plan, Error = ex };
            }
        }

        // What reads the items after the commit gets them as they are stored, so the cache is not connected here.
        return await _executor.ExecuteAsync(plan, cancellationToken).ConfigureAwait(false);
    }
}
