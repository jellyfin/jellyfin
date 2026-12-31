using System;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Creates the item type that belongs to a candidate and fills in what Stage 2 found.
/// </summary>
internal sealed class CarrierFactory
{
    private readonly FolderReader _folders;
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="CarrierFactory"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="localization">The localization manager.</param>
    public CarrierFactory(FolderReader folders, ILocalizationManager localization)
    {
        _folders = folders;
        _localization = localization;
    }

    /// <summary>
    /// Creates a carrier. IDs and references to other items are not set.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="candidate">The candidate.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The carrier, or <c>null</c> if the candidate does not say what the file is.</returns>
    public BaseItem? Create(ScannedFile file, IdentificationCandidate candidate, ScanContext context)
    {
        var item = CreateItem(candidate);
        if (item is null)
        {
            return null;
        }

        var info = candidate.Info;
        item.Path = file.Path;
        item.Name = string.IsNullOrEmpty(info.Name) && info.ExtraType is { } extraType ? GetName(extraType) : info.Name;
        item.ProductionYear = info.Year;
        item.PremiereDate = info.PremiereDate;
        item.IndexNumber = info.IndexNumber;
        item.ParentIndexNumber = info.ParentIndexNumber;
        item.ExtraType = info.ExtraType;
        item.IsInMixedFolder = IsInMixedFolder(file, candidate, context);
        if (!file.IsDirectory)
        {
            item.Size = file.Size;
            item.DateModified = file.LastModifiedUtc;
        }

        foreach (var (provider, id) in info.ProviderIds)
        {
            item.TrySetProviderId(provider, id);
        }

        switch (item)
        {
            case Video video:
                SetVideoFields(video, info);
                break;
            case Audio audio:
                audio.Album = info.Album;
                audio.Artists = info.Artists;
                audio.AlbumArtists = info.AlbumArtists;
                audio.IsShortcut = info.IsShortcut;
                break;
            case Book book:
                book.SeriesName = info.SeriesName;
                break;
            case Playlist playlist:
                playlist.OpenAccess = true;
                playlist.PlaylistMediaType = file.IsDirectory ? MediaType.Unknown : MediaType.Audio;
                break;
        }

        return item;
    }

    private static BaseItem? CreateItem(IdentificationCandidate candidate)
        => candidate.Kind switch
        {
            MediaKind.Movie => new Movie(),
            MediaKind.Video => new Video(),
            MediaKind.Episode => new Episode(),
            MediaKind.MusicVideo => new MusicVideo(),
            MediaKind.Extra => candidate.Info.ExtraType switch
            {
                ExtraType.Trailer => new Trailer(),
                ExtraType.ThemeSong => new Audio(),
                _ => new Video()
            },
            MediaKind.Audio => new Audio(),
            MediaKind.AudioBook => new AudioBook(),
            MediaKind.Book => new Book(),
            MediaKind.Photo => new Photo(),
            MediaKind.Playlist => new Playlist(),
            MediaKind.BoxSet => new BoxSet(),
            _ => null
        };

    private static void SetVideoFields(Video video, ParsedMediaInfo info)
    {
        video.Video3DFormat = info.Video3DFormat;
        video.AdditionalParts = info.AdditionalParts.ToArray();
        video.LocalAlternateVersions = info.AlternateVersions.ToArray();
        video.IsShortcut = info.IsShortcut;
        video.IsPlaceHolder = info.IsStub;
        video.VideoType = info.VideoType ?? VideoType.VideoFile;
        video.IsoType = info.IsoType;

        if (video is Episode episode)
        {
            episode.IndexNumberEnd = info.IndexNumberEnd;
            episode.SeriesName = info.SeriesName;
        }
        else if (video is MusicVideo musicVideo)
        {
            musicVideo.Album = info.Album;
            musicVideo.Artists = info.Artists;
        }
    }

    /// <summary>
    /// Checks whether the folder of a file is about more than that file, so that a <c>poster.jpg</c> in there is not about this one.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="candidate">What it is.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsInMixedFolder(ScannedFile file, IdentificationCandidate candidate, ScanContext context)
    {
        if (file.IsDirectory || candidate.Kind == MediaKind.Photo)
        {
            return false;
        }

        var folderPath = Path.GetDirectoryName(file.Path)!;
        if (candidate.Kind != MediaKind.Extra)
        {
            return FolderReader.IsRoot(folderPath, context) || candidate.Containers.Any(c =>
                string.Equals(c.Path, folderPath, StringComparison.Ordinal) && !(c.Kind == ContainerKind.Folder && candidate.Info.IsAloneInFolder));
        }

        // Next to its owner an extra shares the images of the owner.
        var ownerPath = candidate.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)?.Path;
        var isNextToOwner = string.Equals(ownerPath, folderPath, StringComparison.Ordinal)
            || string.Equals(Path.GetDirectoryName(ownerPath), folderPath, StringComparison.Ordinal);
        return !isNextToOwner && _folders.ReadNeighbour(folderPath, context).Files.Count > 1;
    }

    private string GetName(ExtraType extraType)
        => _localization.GetServerLocalizedString(extraType == ExtraType.Unknown ? "NameExtraUnknown" : "NameExtra" + extraType);
}
