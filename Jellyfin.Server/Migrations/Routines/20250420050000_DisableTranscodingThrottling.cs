using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jellyfin.Server.Migrations.Routines
{
    /// <summary>
    /// Disable transcode throttling for all installations since it is currently broken for certain video formats.
    /// </summary>
    [JellyfinMigration("2025-04-20T05:00:00", nameof(DisableTranscodingThrottling), "4124C2CD-E939-4FFB-9BE9-9B311C413638")]
    internal class DisableTranscodingThrottling : IAsyncMigrationRoutine
    {
        private readonly ILogger<DisableTranscodingThrottling> _logger;
        private readonly IWritableOptions<EncodingOptions> _encodingOptions;

        public DisableTranscodingThrottling(ILogger<DisableTranscodingThrottling> logger, IWritableOptions<EncodingOptions> encodingOptions)
        {
            _logger = logger;
            _encodingOptions = encodingOptions;
        }

        /// <inheritdoc/>
        public Task PerformAsync(CancellationToken cancellationToken)
        {
            // Set EnableThrottling to false since it wasn't used before and may introduce issues
            if (_encodingOptions.Value.EnableThrottling)
            {
                _logger.LogInformation("Disabling transcoding throttling during migration");
                _encodingOptions.Update(o => o.EnableThrottling = false);
            }

            return Task.CompletedTask;
        }
    }
}
