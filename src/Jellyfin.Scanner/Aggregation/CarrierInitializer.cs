using System;
using System.Linq;
using Jellyfin.Scanner.Identification.Folders;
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
/// IDs are derived from path and type the same way as in the legacy scanner, so both scanners give an item the same one.
/// </remarks>
internal sealed class CarrierInitializer
{
    private const string LockMarker = "[dontfetchmeta]";

    private readonly FolderCache<Folder> _rootFolders = new();
    private readonly ILibraryManager _libraryManager;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="CarrierInitializer"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    public CarrierInitializer(ILibraryManager libraryManager, IServerConfigurationManager configurationManager)
    {
        _libraryManager = libraryManager;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Sets the ID, dates and lock of an item that the database does not have yet. The parent has to be set already.
    /// </summary>
    /// <param name="item">The carrier.</param>
    /// <param name="idKey">What the ID is derived from: the path, or something else that is unique if there is none.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <param name="context">The scan context.</param>
    public void InitializeNew(BaseItem item, string idKey, ContainerInfo? parent, ScanContext context)
    {
        item.Id = _libraryManager.GetNewItemId(idKey, item.GetType());
        item.IsLocked = parent?.Item.IsLocked == true || item.Path?.Contains(LockMarker, StringComparison.OrdinalIgnoreCase) == true;

        var entry = string.IsNullOrEmpty(item.Path) ? null : context.DirectoryService.GetFileSystemEntry(item.Path);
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
        => item.ParentId = parent?.Item.Id ?? GetRootFolder(context).Id;

    private Folder GetRootFolder(ScanContext context)
        => _rootFolders.GetOrCreate(
            context,
            context.Root.Path,
            () => _libraryManager.FindByPath(context.Root.Path, true) as Folder
                ?? new Folder { Id = _libraryManager.GetNewItemId(context.Root.Path, typeof(Folder)) });

    private DateTime GetDateCreated(FileSystemMetadata? entry)
        => _configurationManager.GetMetadataConfiguration().UseFileCreationTimeForDateAdded
            && entry is not null
            && entry.CreationTimeUtc != DateTime.MinValue
                ? entry.CreationTimeUtc
                : DateTime.UtcNow;
}
