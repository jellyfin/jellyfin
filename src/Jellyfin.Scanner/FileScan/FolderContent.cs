using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// The media files of one folder and the sidecar files that belong to them.
/// </summary>
/// <remarks>
/// A sidecar belongs to the media file whose name it starts with, the longest one if there are several:
/// <c>Movie.en.srt</c> and <c>Movie-poster.jpg</c> belong to <c>Movie.mkv</c>. Sidecars named after the folder or its
/// role, such as <c>movie.nfo</c> and <c>folder.jpg</c>, belong to every media file of the folder that is not itself
/// named after another one. So <c>Movie.mkv</c> gets <c>movie.nfo</c>, but <c>Movie-trailer.mkv</c> does not. Subtitles
/// only belong to videos: <c>Movie.en.srt</c> is one of <c>Movie.mkv</c>, even next to <c>Movie.en.mka</c>.
/// </remarks>
internal sealed class FolderContent
{
    private readonly List<MediaEntry> _media = [];
    private readonly List<MediaEntry> _photos = [];
    private readonly Dictionary<string, List<MediaEntry>> _mediaByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<MediaEntry>>.AlternateLookup<ReadOnlySpan<char>> _mediaByNameSpan;
    private readonly List<FileSystemMetadata> _folderSidecars = [];
    private readonly bool _hasOwnSidecars;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderContent"/> class.
    /// </summary>
    /// <param name="subfolders">The subfolders that still have to be walked.</param>
    /// <param name="hasOwnSidecars">Whether sidecars named after the folder describe the media files in it.</param>
    public FolderContent(List<FileSystemMetadata> subfolders, bool hasOwnSidecars)
    {
        Subfolders = subfolders;
        _hasOwnSidecars = hasOwnSidecars;
        _mediaByNameSpan = _mediaByName.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>
    /// Gets the subfolders that still have to be walked.
    /// </summary>
    public List<FileSystemMetadata> Subfolders { get; }

    /// <summary>
    /// Gets a value indicating whether there is neither media in the folder nor a subfolder that could hold any.
    /// </summary>
    public bool IsEmpty => HasNoMedia && Subfolders.Count == 0;

    /// <summary>
    /// Gets a value indicating whether there is no media directly in the folder.
    /// </summary>
    public bool HasNoMedia => _media.Count == 0 && _photos.Count == 0;

    /// <summary>
    /// Gets the names of all files in the folder, sidecars and others included.
    /// </summary>
    public IReadOnlyList<string> FileNames { get; init; } = [];

    /// <summary>
    /// Gets the metadata files that describe the folder as a series, season, artist, album or box set.
    /// </summary>
    public List<string> ContainerMetadata { get; } = [];

    /// <summary>
    /// Adds a media file, or a folder that represents one media item. Add all media before any sidecar.
    /// </summary>
    /// <param name="entry">The file or folder.</param>
    public void AddMedia(FileSystemMetadata entry)
    {
        var name = entry.IsDirectory ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        var media = new MediaEntry(entry, name);
        _media.Add(media);

        if (!_mediaByName.TryGetValue(name, out var sameName))
        {
            _mediaByName[name] = sameName = [];
        }

        sameName.Add(media);
    }

    /// <summary>
    /// Adds a photo. Photos have no sidecars.
    /// </summary>
    /// <param name="file">The file.</param>
    public void AddPhoto(FileSystemMetadata file)
        => _photos.Add(new MediaEntry(file, file.Name));

    /// <summary>
    /// Adds a sidecar that is named after a media file.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="canOwn">Tells which media files it can belong to, or <c>null</c> if it can belong to all of them.</param>
    /// <returns><c>false</c> if no media file matches.</returns>
    public bool TryAddSidecar(FileSystemMetadata file, Func<FileSystemMetadata, bool>? canOwn)
    {
        var name = Path.GetFileNameWithoutExtension(file.Name.AsSpan());
        if (FindByPrefix(name, name.Length, canOwn is null ? null : m => canOwn(m.Entry)) is not { } owners)
        {
            return false;
        }

        foreach (var owner in owners)
        {
            owner.Sidecars.Add(file);
        }

        return true;
    }

    /// <summary>
    /// Adds a media file as a sidecar of other media named after it as well, such as an audio track of a video. It stays a media
    /// file of its own.
    /// </summary>
    /// <param name="file">The media file, which must have been added already.</param>
    /// <param name="canOwn">Tells which media files it can belong to.</param>
    public void AddMediaAsSidecar(FileSystemMetadata file, Func<FileSystemMetadata, bool> canOwn)
    {
        var name = Path.GetFileNameWithoutExtension(file.Name.AsSpan());
        foreach (var owner in FindByPrefix(name, name.Length, m => m.Entry != file && canOwn(m.Entry)) ?? [])
        {
            owner.Sidecars.Add(file);
        }
    }

    /// <summary>
    /// Adds a sidecar that describes the folder as a whole.
    /// </summary>
    /// <param name="file">The file.</param>
    public void AddFolderSidecar(FileSystemMetadata file)
    {
        if (_hasOwnSidecars)
        {
            _folderSidecars.Add(file);
        }
    }

    /// <summary>
    /// Creates the scan result for this folder.
    /// </summary>
    /// <param name="libraryId">The library ID.</param>
    /// <param name="containerMetadata">The metadata files of this folder and the folders above it.</param>
    /// <returns>The media files and photos.</returns>
    public IEnumerable<ScannedFile> CreateScannedFiles(Guid libraryId, IReadOnlyList<string> containerMetadata)
    {
        foreach (var media in _media)
        {
            var isNamedAfterOther = FindByPrefix(media.Name, media.Name.Length - 1) is not null;
            yield return media.ToScannedFile(libraryId, isNamedAfterOther ? media.Sidecars : [.. media.Sidecars, .. _folderSidecars], containerMetadata);
        }

        foreach (var photo in _photos)
        {
            yield return photo.ToScannedFile(libraryId, [], containerMetadata);
        }
    }

    // Finds the media with the longest name that the given name starts with, of those that pass the filter. The match has to
    // end at a separator, otherwise "Part 1" would own the files of "Part 10".
    private List<MediaEntry>? FindByPrefix(ReadOnlySpan<char> name, int maxLength, Func<MediaEntry, bool>? filter = null)
    {
        for (var length = maxLength; length > 0; length--)
        {
            if ((length == name.Length || !char.IsLetterOrDigit(name[length]))
                && _mediaByNameSpan.TryGetValue(name[..length], out var media)
                && (filter is null ? media : media.Where(filter).ToList()) is { Count: > 0 } owners)
            {
                return owners;
            }
        }

        return null;
    }

    private sealed record MediaEntry(FileSystemMetadata Entry, string Name)
    {
        public List<FileSystemMetadata> Sidecars { get; } = [];

        public ScannedFile ToScannedFile(Guid libraryId, IReadOnlyList<FileSystemMetadata> sidecars, IReadOnlyList<string> containerMetadata)
            => new()
            {
                Path = Entry.FullName,
                LibraryId = libraryId,
                IsDirectory = Entry.IsDirectory,
                Size = Entry.IsDirectory ? 0 : Entry.Length,
                LastModifiedUtc = Entry.LastWriteTimeUtc,
                CreatedUtc = Entry.CreationTimeUtc,
                SidecarPaths = sidecars.Select(s => s.FullName).ToArray(),
                SidecarsLastModifiedUtc = sidecars.Select(FileDates.GetLastChange).DefaultIfEmpty().Max(),
                ContainerMetadataPaths = containerMetadata
            };
    }
}
