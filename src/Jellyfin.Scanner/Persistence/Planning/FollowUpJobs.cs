using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Lists what is left to do for a file after it was stored.
/// </summary>
internal static class FollowUpJobs
{
    // Everything here comes before a backfill, whose jobs have priority 0 or less. What people notice first, and what is quick, comes first.
    private static readonly (string Type, int Priority)[] _videoJobs =
    [
        (PostProcessingJobTypes.Subtitles, 70),
        (PostProcessingJobTypes.ChapterImages, 60),
        (PostProcessingJobTypes.MediaSegments, 50),
        (PostProcessingJobTypes.Keyframes, 40),
        (PostProcessingJobTypes.Trickplay, 10)
    ];

    private static readonly (string Type, int Priority)[] _audioJobs =
    [
        (PostProcessingJobTypes.Lyrics, 70),
        (PostProcessingJobTypes.MediaSegments, 50),
        (PostProcessingJobTypes.AudioNormalization, 30)
    ];

    /// <summary>
    /// Gets the jobs for new and modified files.
    /// </summary>
    /// <param name="operations">The operations of the plan.</param>
    /// <param name="options">The options of the library.</param>
    /// <param name="correlationId">The correlation ID of the scan.</param>
    /// <returns>The jobs.</returns>
    public static IReadOnlyList<PostProcessingJob> Create(IEnumerable<PersistenceOperation> operations, LibraryOptions options, Guid correlationId)
        => operations
            .Where(o => o.Kind == PersistenceOperationKind.Insert || (o.Kind != PersistenceOperationKind.Delete && o.Source?.WasFileModified == true))
            .SelectMany(o => GetJobs(o.Item!).Select(job => new PostProcessingJob
            {
                ItemId = o.ItemId,
                JobType = job.Type,
                Priority = job.Priority,
                IgnoresSchedule = IsWantedWithScan(job.Type, options),
                CorrelationId = correlationId
            }))
            .ToList();

    private static bool IsWantedWithScan(string type, LibraryOptions options)
        => type switch
        {
            PostProcessingJobTypes.ChapterImages => options.ExtractChapterImagesDuringLibraryScan,
            PostProcessingJobTypes.Trickplay => options.ExtractTrickplayImagesDuringLibraryScan,
            _ => false
        };

    private static (string Type, int Priority)[] GetJobs(BaseItem item)
        => item switch
        {
            { ExtraType: not null } or { IsShortcut: true } => [],
            Video { IsPlaceHolder: true } => [],
            Video => _videoJobs,
            Audio => _audioJobs,
            _ => []
        };
}
