using System;
using System.Linq;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Sets on a carrier what does not depend on its type: the ID, the parent, the dates and the lock.
/// </summary>
/// <remarks>
/// An ID only has to be unique. Everything that finds a stored item again does so before this one is asked for a new ID.
/// </remarks>
internal sealed class CarrierInitializer
{
    private const string LockMarker = "[dontfetchmeta]";

    private readonly IItemIdGenerator _ids;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly LibraryStructures _structures;

    /// <summary>
    /// Initializes a new instance of the <see cref="CarrierInitializer"/> class.
    /// </summary>
    /// <param name="ids">Creates the IDs of new items.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="structures">Where everything is stored.</param>
    public CarrierInitializer(IItemIdGenerator ids, IServerConfigurationManager configurationManager, LibraryStructures structures)
    {
        _ids = ids;
        _configurationManager = configurationManager;
        _structures = structures;
    }

    /// <summary>
    /// Sets the ID, dates and lock of an item that the database does not have yet. The parent has to be set already.
    /// </summary>
    /// <param name="item">The carrier.</param>
    /// <param name="idKey">What the ID can be derived from: the path, or something else that is unique if there is none.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <param name="file">The file of the item, or <c>null</c> if it is a container.</param>
    /// <param name="context">The scan context.</param>
    public void InitializeNew(BaseItem item, string idKey, ContainerInfo? parent, ScannedFile? file, ScanContext context)
    {
        // What was moved away from here keeps its ID, and can be in the same scan.
        var structure = _structures.Get(context);
        item.Id = _ids.Create(idKey, item.GetType(), structure.IsUsed);
        item.IsLocked = parent?.Item.IsLocked == true || item.Path?.Contains(LockMarker, StringComparison.OrdinalIgnoreCase) == true;

        // The file system reports no dates for the folder of a container.
        var entry = ListedFile.Get(file) ?? (file is null ? null : context.DirectoryService.GetFileSystemEntry(file.Path));
        item.DateCreated = GetDateCreated(entry);
        if (entry is not null)
        {
            item.DateModified = entry.LastWriteTimeUtc;
        }
    }

    /// <summary>
    /// Sets the parent.
    /// </summary>
    /// <param name="item">The carrier.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <param name="context">The scan context.</param>
    public void SetParent(BaseItem item, ContainerInfo? parent, ScanContext context)
        => item.ParentId = parent?.Item.Id ?? GetRootFolderId(context);

    /// <summary>
    /// Gets the date on which something was added to the library.
    /// </summary>
    /// <param name="entry">The file or folder, if there is one.</param>
    /// <returns>The date.</returns>
    public DateTime GetDateCreated(FileSystemMetadata? entry)
        => _configurationManager.GetMetadataConfiguration().UseFileCreationTimeForDateAdded
            && entry is not null
            && entry.CreationTimeUtc != DateTime.MinValue
                ? entry.CreationTimeUtc
                : DateTime.UtcNow;

    private Guid GetRootFolderId(ScanContext context)
        => context.Root.FolderId
            ?? _structures.Get(context).FindFolder(typeof(Folder), context.Root.Path)?.ItemId
            ?? _ids.GetLibraryFolderId(context.Root.Path);
}
