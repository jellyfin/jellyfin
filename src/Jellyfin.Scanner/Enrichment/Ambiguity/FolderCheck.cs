using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Scanner.Identification.Tv;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment.Ambiguity;

/// <summary>
/// Looks at the other videos in the folder: episodes rarely come alone, movies usually do.
/// </summary>
internal sealed class FolderCheck : IAmbiguityCheck
{
    private const double Evidence = 0.25;

    private readonly NamingOptions _namingOptions;
    private readonly EpisodeNameParser _episodeNames;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderCheck"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="episodeNames">The parser for episode names.</param>
    public FolderCheck(NamingOptions namingOptions, EpisodeNameParser episodeNames)
    {
        _namingOptions = namingOptions;
        _episodeNames = episodeNames;
    }

    /// <inheritdoc />
    public ValueTask<double> GetEvidenceAsync(
        ScannedFile file,
        IdentificationCandidate candidate,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken)
    {
        // The library root has everything in it, so it says nothing about a single file.
        var folder = Path.GetDirectoryName(file.Path);
        if (file.IsDirectory || string.IsNullOrEmpty(folder) || string.Equals(folder, context.Root.Path, StringComparison.Ordinal))
        {
            return ValueTask.FromResult(0d);
        }

        var hasOtherEpisodes = context.DirectoryService.GetFiles(folder).Any(f => IsOtherEpisode(f.FullName));
        var isConfirmed = candidate.Kind == MediaKind.Episode ? hasOtherEpisodes : !hasOtherEpisodes;
        return ValueTask.FromResult(isConfirmed ? Evidence : 0);

        // What belongs to the file is named like it, so that says no more than the file itself, unless its name leaves no doubt.
        bool IsOtherEpisode(string path)
            => !string.Equals(path, file.Path, StringComparison.Ordinal)
                && VideoResolver.IsVideoFile(path, _namingOptions)
                && _episodeNames.ParseStrictly(path, false) is not null
                && (!candidate.Info.AlternateVersions.Concat(candidate.Info.AdditionalParts).Contains(path, StringComparer.Ordinal)
                    || _episodeNames.IsUnmistakable(path, false))
                && ExtraRuleResolver.GetExtraInfo(path, _namingOptions, folder).ExtraType is null;
    }
}
