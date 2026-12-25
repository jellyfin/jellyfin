using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.System;

namespace Jellyfin.Server.Migrations.Routines;

/// <summary>
/// Migration to add the default cast receivers to the system config.
/// </summary>
[JellyfinMigration("2025-04-20T16:00:00", nameof(AddDefaultCastReceivers), "34A1A1C4-5572-418E-A2F8-32CDFE2668E8", RunMigrationOnSetup = true)]
public class AddDefaultCastReceivers : IAsyncMigrationRoutine
{
    private readonly IWritableOptions<ServerConfiguration> _serverConfig;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddDefaultCastReceivers"/> class.
    /// </summary>
    /// <param name="serverConfig">Instance of the Server configuration.</param>
    public AddDefaultCastReceivers(IWritableOptions<ServerConfiguration> serverConfig)
    {
        _serverConfig = serverConfig;
    }

    /// <inheritdoc />
    public Task PerformAsync(CancellationToken cancellationToken)
    {
        _serverConfig.Update(value =>
        {
            value.CastReceiverApplications =
            [
                new()
                {
                    Id = "F007D354",
                    Name = "Stable"
                },
                new()
                {
                    Id = "6F511C87",
                    Name = "Unstable"
                }
            ];
        });

        return Task.CompletedTask;
    }
}
