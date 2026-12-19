using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Library;

namespace Emby.Server.Implementations.Data;

/// <summary>
/// Refreshes the database statistics after every library scan.
/// </summary>
/// <remarks>
/// The scheduled optimization skips itself while a scan runs, so without this the first scan of a new server
/// leaves every query planned for an empty library until the next scheduled run.
/// </remarks>
#pragma warning disable CS0618 // ILibraryPostScanTask is obsolete, but it still has to run
public class RefreshDatabaseStatisticsPostScanTask : ILibraryPostScanTask
#pragma warning restore CS0618
{
    private readonly IJellyfinDatabaseProvider _databaseProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshDatabaseStatisticsPostScanTask"/> class.
    /// </summary>
    /// <param name="databaseProvider">The database provider.</param>
    public RefreshDatabaseStatisticsPostScanTask(IJellyfinDatabaseProvider databaseProvider)
    {
        _databaseProvider = databaseProvider;
    }

    /// <inheritdoc />
    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        await _databaseProvider.RefreshStatistics(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }
}
