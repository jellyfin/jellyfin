using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Lists what is left to do for a file after it was stored.
/// </summary>
internal static class FollowUpJobs
{
    private static readonly string[] _videoJobs =
    [
        PostProcessingJobTypes.Subtitles,
        PostProcessingJobTypes.Keyframes,
        PostProcessingJobTypes.ChapterImages,
        PostProcessingJobTypes.Trickplay,
        PostProcessingJobTypes.MediaSegments
    ];

    private static readonly string[] _audioJobs =
    [
        PostProcessingJobTypes.Lyrics,
        PostProcessingJobTypes.AudioNormalization,
        PostProcessingJobTypes.MediaSegments
    ];

    /// <summary>
    /// Gets the jobs for new and modified files.
    /// </summary>
    /// <param name="operations">The operations of the plan.</param>
    /// <param name="correlationId">The correlation ID of the scan.</param>
    /// <returns>The jobs.</returns>
    public static IReadOnlyList<PostProcessingJob> Create(IEnumerable<PersistenceOperation> operations, Guid correlationId)
        => operations
            .Where(o => o.Kind == PersistenceOperationKind.Insert || (o.Kind != PersistenceOperationKind.Delete && o.Source?.WasFileModified == true))
            .SelectMany(o => GetTypes(o.Item!).Select(type => new PostProcessingJob { Id = Guid.NewGuid(), ItemId = o.ItemId, JobType = type, CorrelationId = correlationId }))
            .ToList();

    private static string[] GetTypes(BaseItem item)
        => item switch
        {
            { ExtraType: not null } or { IsShortcut: true } => [],
            Video { IsPlaceHolder: true } => [],
            Video => _videoJobs,
            Audio => _audioJobs,
            _ => []
        };
}
