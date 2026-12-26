using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Emby.Server.Implementations.Data;

/// <summary>
/// Refreshes the database statistics after every library scan.
/// </summary>
/// <remarks>
/// The scheduled optimization skips itself while a scan runs, so without this the first scan of a new server
/// leaves every query planned for an empty library until the next scheduled run.
/// </remarks>
public class DatabaseStatisticsAggregator : IScanAggregator
{
    private readonly IJellyfinDatabaseProvider _databaseProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="DatabaseStatisticsAggregator"/> class.
    /// </summary>
    /// <param name="databaseProvider">The database provider.</param>
    public DatabaseStatisticsAggregator(IJellyfinDatabaseProvider databaseProvider)
    {
        _databaseProvider = databaseProvider;
    }

    /// <inheritdoc />
    public string Name => "Database statistics";

    /// <summary>
    /// Gets the order. This comes last, so that the statistics include what the others write.
    /// </summary>
    public int Order => int.MaxValue;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public async ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Request.Mode is ScanMode.ScanAll or ScanMode.ScanChanged)
        {
            await _databaseProvider.RefreshStatistics(cancellationToken).ConfigureAwait(false);
        }

        return null;
    }
}
