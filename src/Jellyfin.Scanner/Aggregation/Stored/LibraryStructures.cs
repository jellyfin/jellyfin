using System;
using System.Runtime.CompilerServices;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Keeps the structure of each library that a scan is looking at.
/// </summary>
internal sealed class LibraryStructures
{
    private readonly ConditionalWeakTable<FileScanScope, OnDemand<Guid, LibraryStructure>> _structures = new();
    private readonly IKnownItemIndex _items;
    private readonly ILibraryManager _libraryManager;
    private readonly IItemIdentityService _identities;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryStructures"/> class.
    /// </summary>
    /// <param name="items">Reads where the items are.</param>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="identities">Tells which items are the same.</param>
    public LibraryStructures(IKnownItemIndex items, ILibraryManager libraryManager, IItemIdentityService identities)
    {
        _items = items;
        _libraryManager = libraryManager;
        _identities = identities;
    }

    /// <summary>
    /// Gets the structure of the library that is being scanned. It is loaded when the scan needs it first, with the files of the folders
    /// that are scanned.
    /// </summary>
    /// <param name="context">The scan context.</param>
    /// <returns>The structure.</returns>
    public LibraryStructure Get(ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var structure = _structures.GetOrCreateValue(context.Scope).Get(context.Root.LibraryId, id => new LibraryStructure(id, _items, _libraryManager, _identities));
        structure.LoadFiles(context.Root.StartPath is null ? null : context.Root.Scope);
        return structure;
    }

    /// <summary>
    /// Releases the structure of a library, because the scan has found everything in it.
    /// </summary>
    /// <param name="scope">The scope of the scan.</param>
    /// <param name="libraryId">The ID of the library.</param>
    public void Release(FileScanScope scope, Guid libraryId)
    {
        if (_structures.TryGetValue(scope, out var structures))
        {
            structures.Remove(libraryId);
        }
    }
}
