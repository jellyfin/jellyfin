using System;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Works out the options of Stage 3 from those of the request.
/// </summary>
internal static class EnrichmentSettings
{
    /// <summary>
    /// Creates the options.
    /// </summary>
    /// <param name="context">The scan context.</param>
    /// <returns>The options.</returns>
    public static EnrichmentOptions Create(ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var isImagesOnly = context.Request.Mode == ScanMode.ImagesOnly;
        var refresh = context.Request.RefreshOptions;
        return new EnrichmentOptions
        {
            CorrelationId = context.CorrelationId,
            LibraryOptions = context.LibraryOptions,
            AllowMediaProbe = !isImagesOnly,
            RefreshOptions = isImagesOnly ? refresh with { MetadataRefreshMode = MetadataRefreshMode.None, ReplaceAllMetadata = false } : refresh
        };
    }
}
