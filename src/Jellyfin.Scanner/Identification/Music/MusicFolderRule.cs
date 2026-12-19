using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Naming.Audio;
using Emby.Naming.Common;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Music;

/// <summary>
/// Recognises artist and album folders in music libraries.
/// </summary>
internal sealed class MusicFolderRule : IFolderRule
{
    private readonly NamingOptions _namingOptions;
    private readonly AlbumParser _albumParser;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicFolderRule"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="folders">The folder reader.</param>
    public MusicFolderRule(NamingOptions namingOptions, FolderReader folders)
    {
        _namingOptions = namingOptions;
        _albumParser = new AlbumParser(namingOptions);
        _folders = folders;
    }

    /// <inheritdoc />
    public int Order => 20;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
    {
        if (context.CollectionType != CollectionType.music || parents.Any(p => p.Kind == ContainerKind.MusicAlbum))
        {
            return null;
        }

        if (!parents.Any(p => p.Kind == ContainerKind.MusicArtist)
            && (metadataPaths.FindMetadata("artist.nfo") is not null || HoldsAlbums(folder, context)))
        {
            return new LibraryFolder(folder.Path, ContainerKind.MusicArtist);
        }

        return IsAlbum(folder, context) ? new LibraryFolder(folder.Path, ContainerKind.MusicAlbum) : null;
    }

    private bool HoldsAlbums(FolderListing folder, ScanContext context)
        => folder.Subfolders.Any(f => _namingOptions.ArtistSubfolders.Contains(f.Name, StringComparer.OrdinalIgnoreCase))
            || folder.Subfolders.Any(f => !_albumParser.IsMultiPart(f.FullName) && IsAlbum(_folders.ReadNeighbour(f.FullName, context), context));

    // An album has tracks in its folder, or only in folders for its discs.
    private bool IsAlbum(FolderListing folder, ScanContext context)
    {
        if (HasTracks(folder))
        {
            return true;
        }

        var foldersWithTracks = folder.Subfolders.Where(f => HasTracks(_folders.ReadNeighbour(f.FullName, context))).ToList();
        return foldersWithTracks.Count > 0 && foldersWithTracks.All(f => _albumParser.IsMultiPart(f.FullName));
    }

    private bool HasTracks(FolderListing folder) => folder.Files.Any(f => AudioFileParser.IsAudioFile(f.FullName, _namingOptions));
}
