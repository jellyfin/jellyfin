using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Photo;
using Jellyfin.Scanner.Identification.Tv;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// Groups the video files of a folder into videos: stacked parts, versions of the same video and discs.
/// </summary>
internal sealed partial class VideoFolderReader
{
    private readonly FolderCache<VideoFolder> _cache = new();
    private readonly NamingOptions _namingOptions;
    private readonly VideoListResolver _videoListResolver;
    private readonly FolderReader _folders;
    private readonly EpisodeNameParser _episodeNames;
    private readonly PhotoRules _photos;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoFolderReader"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="videoListResolver">The video list resolver.</param>
    /// <param name="folders">The folder reader.</param>
    /// <param name="episodeNames">The episode name parser.</param>
    /// <param name="photos">The photo rules.</param>
    public VideoFolderReader(
        NamingOptions namingOptions,
        VideoListResolver videoListResolver,
        FolderReader folders,
        EpisodeNameParser episodeNames,
        PhotoRules photos)
    {
        _namingOptions = namingOptions;
        _videoListResolver = videoListResolver;
        _folders = folders;
        _episodeNames = episodeNames;
        _photos = photos;
    }

    /// <summary>
    /// Gets what the videos of a library are, going by its content type.
    /// </summary>
    /// <param name="context">The scan context.</param>
    /// <param name="folders">The folders the video lies in.</param>
    /// <returns>The kind, or <c>null</c> if the library has no videos.</returns>
    public static MediaKind? GetKind(ScanContext context, IReadOnlyList<LibraryFolder> folders)
        => context.CollectionType switch
        {
            CollectionType.tvshows => MediaKind.Episode,
            CollectionType.movies => MediaKind.Movie,
            CollectionType.musicvideos => MediaKind.MusicVideo,
            CollectionType.homevideos or CollectionType.photos => MediaKind.Video,
            null => folders.Any(f => f.Kind == ContainerKind.Series) ? MediaKind.Episode : MediaKind.Movie,
            _ => null
        };

    /// <summary>
    /// Checks whether the scan found a file as a video: a video file, a stub, or a disc folder.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns><c>true</c> if it is a video.</returns>
    public bool IsVideo(ScannedFile file)
        => file.IsDirectory
            || VideoResolver.IsVideoFile(file.Path, _namingOptions)
            || VideoResolver.IsStubFile(file.Path, _namingOptions);

    /// <summary>
    /// Finds the video that a scanned file stands for.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="kind">The kind of the videos in the folder.</param>
    /// <param name="folders">The folders the file lies in.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The video and its kind, or <c>null</c> if the file belongs to another video, or is a sample.</returns>
    public (VideoItem Item, MediaKind Kind)? Find(ScannedFile file, MediaKind kind, IReadOnlyList<LibraryFolder> folders, ScanContext context)
    {
        var folder = Read(Path.GetDirectoryName(file.Path)!, kind, folders, context);
        var item = folder.Find(file.Path);
        if (item is null && file.IsDirectory && !folder.IsAdditionalPart(file.Path))
        {
            item = CreateDisc(file.Path, Path.GetFileName(file.Path));
        }

        return item is null ? null : (item, folder.Kind);
    }

    /// <summary>
    /// Checks whether a file that is no video of its own is a sample of one.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="kind">The kind of the videos in the folder.</param>
    /// <param name="folders">The folders the file lies in.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsSample(ScannedFile file, MediaKind kind, IReadOnlyList<LibraryFolder> folders, ScanContext context)
        => Read(Path.GetDirectoryName(file.Path)!, kind, folders, context).IsSample(file.Path);

    /// <summary>
    /// Groups the videos of a folder.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="kind">The kind of the videos in it.</param>
    /// <param name="folders">The folders above the videos, which can include the folder itself.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The videos.</returns>
    public VideoFolder Read(string path, MediaKind kind, IReadOnlyList<LibraryFolder> folders, ScanContext context)
    {
        var series = folders.FirstOrDefault(f => f.Kind == ContainerKind.Series);
        var isInSeries = series is not null;
        var isInKnownSeries = series is { IsGuess: false };
        return _cache.GetOrCreate(
            context,
            $"{kind}:{isInSeries}:{isInKnownSeries}:{path}",
            () =>
            {
                var listing = _folders.Read(path, context);
                var folder = Create(listing, kind, isInSeries, isInKnownSeries, context);
                return folder.Items is [{ IsDirectory: false } item] && IsAlone(item, folder.Kind, listing, context)
                    ? new VideoFolder(folder.Kind, [item with { IsAlone = true }], folder.Samples)
                    : folder;
            });
    }

    // If it is alone, deleting the video deletes the folder as well, so nothing else may be in there.
    private bool IsAlone(VideoItem item, MediaKind kind, FolderListing folder, ScanContext context)
        => item.HasOwnFolder
            || (!FolderReader.IsRoot(folder.Path, context)
                && !BoxSetFolder.IsBoxSet(folder.Name, folder.Files)
                && (kind is MediaKind.Movie or MediaKind.MusicVideo || (kind == MediaKind.Video && context.CollectionType is not null))
                && !folder.Subfolders.Any(f => !_namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name) && HoldsMedia(f.FullName, context)));

    private bool HoldsMedia(string path, ScanContext context)
    {
        var folder = _folders.ReadNeighbour(path, context);
        return folder.Files.Any(f => VideoResolver.IsVideoFile(f.FullName, _namingOptions)
                || VideoResolver.IsStubFile(f.FullName, _namingOptions)
                || (context.Root.HasPhotos && _photos.IsPhoto(f.FullName)))
            || _folders.GetDiscKind(folder, context) is not null
            || folder.Subfolders.Any(f => HoldsMedia(f.FullName, context));
    }

    private VideoFolder Create(FolderListing folder, MediaKind kind, bool isInSeries, bool isInKnownSeries, ScanContext context)
    {
        var isMixedLibrary = context.CollectionType is null;
        var canBeEpisodes = kind == MediaKind.Episode || (kind == MediaKind.Movie && isMixedLibrary);
        if (kind == MediaKind.Movie && isMixedLibrary && folder.HasFile("season.nfo"))
        {
            // Not a movie, but there is no series for it to belong to either.
            kind = MediaKind.Video;
        }

        var parseName = kind is MediaKind.Movie or MediaKind.Episode;
        var videos = folder.Files
            .Select(f => VideoResolver.Resolve(f.FullName, false, _namingOptions, parseName, folder.Path))
            .OfType<VideoFileInfo>()
            .ToList();

        // Next to another video it is a sample of that one. Alone, it has the word in its title, such as "Free Sample (2012)". In a
        // library without content type, the episodes of a series are not checked, so that one with such a title is found as well.
        var samples = videos.Where(v => SampleRegex().IsMatch(Path.GetFileName(v.Path))).Select(v => v.Path).ToHashSet(StringComparer.Ordinal);
        if ((isMixedLibrary && isInKnownSeries) || !videos.Exists(v => v.ExtraType is null && !samples.Contains(v.Path)))
        {
            samples.Clear();
        }

        videos.RemoveAll(v => samples.Contains(v.Path));

        var isRoot = FolderReader.IsRoot(folder.Path, context);
        var subfolders = folder.Subfolders.Where(f => !_namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name)).Select(f => f.FullName).ToList();

        // Without a content type, the folder is read once for movies and once for episodes, and what a file is, is decided later. Both
        // have to find the same videos in it: a file that only one of them takes for a version of another would get lost.
        var areEpisodes = canBeEpisodes
            && !isInSeries
            && (!isMixedLibrary || HasEpisodes(videos, !isRoot && subfolders.Count == 0, context));
        if (!isRoot && kind != MediaKind.Episode)
        {
            var items = areEpisodes ? GroupByEpisode(videos, context) : Group(videos, kind, true, context);
            if (items.Count == 0)
            {
                return new VideoFolder(kind, FindMultiDiscVideo(subfolders, context) is { } multiDisc ? [multiDisc] : [], samples);
            }

            // The folder of a box set is about the box set, even if there is only one movie in it so far.
            if (items.Count == 1 && subfolders.Count == 0 && !BoxSetFolder.IsBoxSet(folder.Name, folder.Files) && kind is MediaKind.Movie or MediaKind.MusicVideo)
            {
                return new VideoFolder(
                    kind,
                    [items[0] with { HasOwnFolder = true, Name = kind == MediaKind.Movie ? folder.Name : items[0].Name }],
                    samples);
            }
        }

        if (areEpisodes)
        {
            return new VideoFolder(kind, GroupByEpisode(videos, context), samples);
        }

        if (kind == MediaKind.Episode && !isInSeries)
        {
            // One movie with a name like that of an episode.
            return new VideoFolder(kind, Group(videos, MediaKind.Movie, true, context), samples);
        }

        var supportMultiVersion = kind is MediaKind.Episode or MediaKind.MusicVideo || (kind == MediaKind.Movie && !isMixedLibrary);
        return new VideoFolder(kind, Group(videos, kind, supportMultiVersion, context), samples);
    }

    // "8x10 (2009).mkv" and "8x10 (2009) - 1080p.mkv" only look like episodes. Going by their names and that of the folder, they are
    // versions of one movie.
    private bool HasEpisodes(List<VideoFileInfo> videos, bool canBeOneMovie, ScanContext context)
    {
        var episodes = videos.Where(v => v.ExtraType is null && _episodeNames.ParseStrictly(v.Path, false) is not null).ToList();
        return episodes.Count > 0
            && (!canBeOneMovie
                || episodes.Exists(v => _episodeNames.IsUnmistakable(v.Path, false))
                || Group(videos, MediaKind.Movie, true, context).Count > 1);
    }

    // Versions of an episode are found by its number alone, but outside of a series every file can be from another one.
    private List<VideoItem> GroupByEpisode(List<VideoFileInfo> videos, ScanContext context)
        => _episodeNames.GroupBySeries(videos, v => _episodeNames.Parse(v.Path, false)?.SeriesName)
            .SelectMany(g => Group(g.ToList(), MediaKind.Episode, true, context))
            .ToList();

    private List<VideoItem> Group(List<VideoFileInfo> videos, MediaKind kind, bool supportMultiVersion, ScanContext context)
    {
        var parseName = kind is MediaKind.Movie or MediaKind.Episode;
        var collectionType = kind == MediaKind.Episode ? CollectionType.tvshows : context.CollectionType;
        var items = new List<VideoItem>();
        if (videos.Count == 0)
        {
            return items;
        }

        var folderPath = Path.GetDirectoryName(videos[0].Path);
        foreach (var video in _videoListResolver.Resolve(videos, supportMultiVersion, parseName, folderPath, collectionType).Where(v => v.ExtraType is null))
        {
            var first = video.Files[0];
            items.Add(new VideoItem(first.Path, (parseName ? video.Name : null) ?? first.Name)
            {
                Year = video.Year,
                IsStub = first.IsStub,
                StubType = first.IsStub ? first.StubType : null,
                Video3DFormat = GetVideo3DFormat(first.Is3D, first.Format3D),
                AdditionalParts = video.Files.Skip(1).Select(f => f.Path).ToArray(),
                AlternateVersions = video.AlternateVersions.Select(v => v.Files[0].Path).ToArray(),
                OtherFiles = video.Files.Skip(1).Concat(video.AlternateVersions.Select(v => v.Files[0])).Select(Describe).ToArray()
            });
        }

        return items;
    }

    // A movie on several discs, each in a folder of its own.
    private VideoItem? FindMultiDiscVideo(List<string> subfolders, ScanContext context)
    {
        var discs = subfolders
            .Select(p => (Path: p, Kind: _folders.GetDiscKind(_folders.ReadNeighbour(p, context), context)))
            .Where(d => d.Kind is not null)
            .OrderBy(d => d.Path, StringComparer.Ordinal)
            .ToList();

        if (discs.Select(d => d.Kind).Distinct().Count() != 1)
        {
            return null;
        }

        var stacks = StackResolver.ResolveDirectories(discs.Select(d => d.Path), _namingOptions).ToList();
        return stacks.Count == 1
            ? CreateDisc(discs[0].Path, stacks[0].Name) with { AdditionalParts = discs.Skip(1).Select(d => d.Path).ToArray() }
            : null;
    }

    private static ParsedVideoFile Describe(VideoFileInfo file)
        => new(file.Path)
        {
            IsStub = file.IsStub,
            StubType = file.IsStub ? file.StubType : null,
            Video3DFormat = GetVideo3DFormat(file.Is3D, file.Format3D)
        };

    private VideoItem CreateDisc(string path, string name)
    {
        var format3D = Format3DParser.Parse(path, _namingOptions);
        return new VideoItem(path, name)
        {
            IsDirectory = true,
            HasOwnFolder = true,
            Year = VideoResolver.CleanDateTime(name, _namingOptions).Year,
            Video3DFormat = GetVideo3DFormat(format3D.Is3D, format3D.Format3D)
        };
    }

    private static Video3DFormat? GetVideo3DFormat(bool is3D, string? format)
        => !is3D
            ? null
            : format?.ToUpperInvariant() switch
            {
                "FSBS" => Video3DFormat.FullSideBySide,
                "FTAB" => Video3DFormat.FullTopAndBottom,
                "HSBS" or "SBS" or "SBS3D" => Video3DFormat.HalfSideBySide,
                "HTAB" or "TAB" => Video3DFormat.HalfTopAndBottom,
                "MVC" => Video3DFormat.MVC,
                _ => null
            };

    [GeneratedRegex(@"\bsample\b", RegexOptions.IgnoreCase)]
    private static partial Regex SampleRegex();
}
