using System;
using System.Linq;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Adds to a new item what is only known about it under its old path.
/// </summary>
internal sealed class MovedItemUpdater
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly IFileComparer _files;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovedItemUpdater"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="files">Compares files.</param>
    public MovedItemUpdater(ILibraryManager libraryManager, IFileSystem fileSystem, IFileComparer files)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _files = files;
    }

    /// <summary>
    /// Updates an item whose stored counterpart was found.
    /// </summary>
    /// <param name="item">The item.</param>
    public void Update(PlanItem item)
    {
        var found = item.Item;
        var stored = item.Stored!;

        // Another file of the same movie: what was extracted from the old one is of no use.
        var isOtherFile = item.Container is null && _files.HasChanged(stored.DateModified, stored.Size, found.DateModified, found.Size);
        if (isOtherFile && item.Source is not null)
        {
            item.Source = item.Source with { WasFileModified = true };
        }

        // A playlist or box set that is not read yet comes without images.
        var images = item.Source is { MetadataChanged: false, ImagesChanged: false }
            ? stored.ImageInfos.Where(i => IsInFolderOf(stored, i)).ToArray()
            : GetImages(found, stored);

        // What the user edited does not come from anywhere else.
        if (stored.IsLocked || stored.LockedFields.Length > 0)
        {
            StoredItemLoader.Update(stored, found);
            stored.Size = found.Size;
            stored.DateModified = found.DateModified;
            item.Item = stored;
            item.IsChanged = true;
            if (item.Source is not null)
            {
                item.Source = item.Source with { People = _libraryManager.GetPeople(stored) };
            }
        }
        else
        {
            found.DateCreated = stored.DateCreated;
            found.PreferredMetadataLanguage = stored.PreferredMetadataLanguage;
            found.PreferredMetadataCountryCode = stored.PreferredMetadataCountryCode;
            found.CustomRating ??= stored.CustomRating;
            if (found is Video video && stored is Video storedVideo)
            {
                // Versions that the user linked.
                video.LinkedAlternateVersions = storedVideo.LinkedAlternateVersions;
                video.PrimaryVersionId = storedVideo.PrimaryVersionId;
            }
        }

        item.Item.ImageInfos = images;
    }

    // Images that were downloaded for the new item are in a folder that belongs to the ID it does not get.
    private ItemImageInfo[] GetImages(BaseItem found, BaseItem stored)
    {
        return found.ImageInfos
            .Where(i => !IsTemporary(i) || !stored.ImageInfos.Any(s => IsKept(s, i)))
            .Concat(stored.ImageInfos.Where(s => found.ImageInfos.Any(i => IsTemporary(i) && IsKept(s, i))))
            .ToArray();

        bool IsTemporary(ItemImageInfo image) => IsInFolderOf(found, image);

        bool IsKept(ItemImageInfo storedImage, ItemImageInfo image) => storedImage.Type == image.Type && IsInFolderOf(stored, storedImage);
    }

    // The folder in which the server keeps what does not lie next to the file.
    private bool IsInFolderOf(BaseItem item, ItemImageInfo image) => image.IsLocalFile && _fileSystem.ContainsSubPath(item.GetInternalMetadataPath(), image.Path);
}
