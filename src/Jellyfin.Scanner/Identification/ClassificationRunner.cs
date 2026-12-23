using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Video;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identification;

/// <summary>
/// Runs a file through all classifiers and puts their answers together.
/// </summary>
internal sealed class ClassificationRunner
{
    private readonly IReadOnlyList<IFileClassificationProvider> _classifiers;
    private readonly FolderReader _folders;
    private readonly VideoTypeReader _videoTypes;
    private readonly ILogger<ClassificationRunner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClassificationRunner"/> class.
    /// </summary>
    /// <param name="classifiers">The classifiers.</param>
    /// <param name="folders">Lists folders.</param>
    /// <param name="videoTypes">Tells how videos are stored.</param>
    /// <param name="logger">The logger.</param>
    public ClassificationRunner(IEnumerable<IFileClassificationProvider> classifiers, FolderReader folders, VideoTypeReader videoTypes, ILogger<ClassificationRunner> logger)
    {
        _classifiers = classifiers.OrderBy(c => c.Order).ToList();
        _folders = folders;
        _videoTypes = videoTypes;
        _logger = logger;
    }

    /// <summary>
    /// Identifies a file.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The result, with the best candidate first. It has no candidates if the file belongs to another item.
    /// <c>null</c> if nothing is known about the file: no classifier recognised it, it could not be read, or it was
    /// removed. Then whatever the database has for it must be left alone.
    /// </returns>
    public async ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(context);

        if (file.ChangeKind == FileChangeKind.Removed)
        {
            return null;
        }

        var candidates = new List<IdentificationCandidate>();
        foreach (var classifier in _classifiers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IdentificationResult? result;
            try
            {
                result = classifier.CanClassify(file, context)
                    ? await classifier.ClassifyAsync(file, context, cancellationToken).ConfigureAwait(false)
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The next classifier would decide without knowing what this one could not read, and could be wrong.
                _logger.LogError(ex, "Unable to identify {Path}, leaving it as it is", file.Path);
                return null;
            }
#pragma warning disable CA1031 // A broken plugin must not stop the scan.
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                _logger.LogError(ex, "Classifier {Classifier} failed for {Path}", classifier.Name, file.Path);
                continue;
            }

            if (result is null)
            {
                continue;
            }

            if (result.IsConclusive && result.Candidates.Count == 0)
            {
                return result;
            }

            foreach (var candidate in result.Candidates)
            {
                Add(candidates, candidate with { ProviderName = candidate.ProviderName ?? classifier.Name });
            }

            if (result.IsConclusive)
            {
                break;
            }
        }

        if (candidates.Count == 0)
        {
            _logger.LogDebug("Not recognised: {Path}", file.Path);
            return null;
        }

        try
        {
            return new IdentificationResult
            {
                File = file,
                Candidates = candidates.OrderByDescending(c => c.Confidence).Select(c => Complete(c, file, context)).ToList()
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Unable to identify {Path}, leaving it as it is", file.Path);
            return null;
        }
    }

    private static void Add(List<IdentificationCandidate> candidates, IdentificationCandidate candidate)
    {
        var index = candidates.FindIndex(c => c.Kind == candidate.Kind);
        if (index < 0)
        {
            candidates.Add(candidate);
        }
        else
        {
            candidates[index] = candidates[index] with
            {
                Confidence = Math.Max(candidates[index].Confidence, candidate.Confidence),
                Info = Merge(candidates[index].Info, candidate.Info),
                Containers = candidates[index].Containers.Count > 0 ? candidates[index].Containers : candidate.Containers
            };
        }
    }

    private static ParsedMediaInfo Merge(ParsedMediaInfo first, ParsedMediaInfo second)
    {
        var providerIds = new Dictionary<string, string>(first.ProviderIds, StringComparer.OrdinalIgnoreCase);
        foreach (var (provider, id) in second.ProviderIds)
        {
            providerIds[provider] = id;
        }

        return new ParsedMediaInfo
        {
            Name = string.IsNullOrEmpty(second.Name) ? first.Name : second.Name,
            Year = second.Year ?? first.Year,
            PremiereDate = second.PremiereDate ?? first.PremiereDate,
            IndexNumber = second.IndexNumber ?? first.IndexNumber,
            IndexNumberEnd = second.IndexNumberEnd ?? first.IndexNumberEnd,
            ParentIndexNumber = second.ParentIndexNumber ?? first.ParentIndexNumber,
            SeriesName = second.SeriesName ?? first.SeriesName,
            Album = second.Album ?? first.Album,
            AlbumArtists = second.AlbumArtists.Count > 0 ? second.AlbumArtists : first.AlbumArtists,
            Artists = second.Artists.Count > 0 ? second.Artists : first.Artists,
            ExtraType = second.ExtraType ?? first.ExtraType,
            Video3DFormat = second.Video3DFormat ?? first.Video3DFormat,
            IsStub = second.IsStub || first.IsStub,
            StubType = second.StubType ?? first.StubType,
            VideoType = second.VideoType ?? first.VideoType,
            IsoType = second.IsoType ?? first.IsoType,
            IsAloneInFolder = second.IsAloneInFolder || first.IsAloneInFolder,
            AdditionalParts = second.AdditionalParts.Count > 0 ? second.AdditionalParts : first.AdditionalParts,
            AlternateVersions = second.AlternateVersions.Count > 0 ? second.AlternateVersions : first.AlternateVersions,
            OtherFiles = second.OtherFiles.Count > 0 ? second.OtherFiles : first.OtherFiles,
            ProviderIds = providerIds
        };
    }

    // What follows from the file itself, whichever classifier recognised it.
    private IdentificationCandidate Complete(IdentificationCandidate candidate, ScannedFile file, ScanContext context)
    {
        var info = candidate.Info with { IsShortcut = !file.IsDirectory && VideoTypeReader.IsShortcut(file.Path) };

        // An extra without a name is called after its type later.
        if (candidate.Kind != MediaKind.Extra && string.IsNullOrEmpty(info.Name))
        {
            info = info with { Name = file.IsDirectory ? Path.GetFileName(file.Path) : Path.GetFileNameWithoutExtension(file.Path) };
        }

        if (info.VideoType is null && candidate.Kind is (MediaKind.Movie or MediaKind.Video or MediaKind.Episode or MediaKind.MusicVideo or MediaKind.Extra))
        {
            var (videoType, isoType) = _videoTypes.Read(file.Path, file.IsDirectory, info.StubType, context);
            info = info with { VideoType = videoType, IsoType = isoType };
        }

        return candidate with
        {
            Info = info with
            {
                OtherFiles = info.AdditionalParts.Concat(info.AlternateVersions)
                    .Select(p => Complete(info.OtherFiles.FirstOrDefault(f => string.Equals(f.Path, p, StringComparison.Ordinal)) ?? new ParsedVideoFile(p), file.IsDirectory, context))
                    .ToList()
            }
        };
    }

    // The other files of a disc folder are such folders as well.
    private ParsedVideoFile Complete(ParsedVideoFile other, bool isDirectory, ScanContext context)
    {
        other = other with { IsShortcut = !isDirectory && VideoTypeReader.IsShortcut(other.Path) };
        if (!isDirectory
            && Path.GetDirectoryName(other.Path) is { Length: > 0 } folder
            && _folders.ReadNeighbour(folder, context).Files.FirstOrDefault(f => string.Equals(f.FullName, other.Path, StringComparison.Ordinal)) is { } entry)
        {
            other = other with { Size = entry.Length, LastModifiedUtc = entry.LastWriteTimeUtc, CreatedUtc = entry.CreationTimeUtc };
        }

        if (other.VideoType is not null)
        {
            return other;
        }

        var (videoType, isoType) = _videoTypes.Read(other.Path, isDirectory, other.StubType, context);
        return other with { VideoType = videoType, IsoType = isoType };
    }
}
