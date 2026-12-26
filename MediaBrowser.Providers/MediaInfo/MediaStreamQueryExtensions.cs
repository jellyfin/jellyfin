using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// Runs a <see cref="MediaStreamQuery"/> on streams that are not stored.
/// </summary>
internal static class MediaStreamQueryExtensions
{
    /// <summary>
    /// Gets the streams that a query asks for.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="streams">All streams of the item.</param>
    /// <returns>The streams that match.</returns>
    public static IReadOnlyList<MediaStream> Filter(this MediaStreamQuery query, IReadOnlyList<MediaStream> streams)
        => streams.Where(s => (query.Type is null || s.Type == query.Type) && (query.Index is null || s.Index == query.Index)).ToList();
}
