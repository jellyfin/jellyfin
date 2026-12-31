using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library;

/// <summary>
/// Stores the libraries and the folders they consist of as they are configured. What is in those folders is up to the scanner.
/// </summary>
/// <remarks>
/// A library is a directory below the user views path. It has a <c>.mblink</c> file for each of its folders, and a
/// <c>.collection</c> file that is named after its type.
/// <para>
/// It is not part of any stage. Everything a scan stores refers to these folders, so they have to be there before it starts.
/// The server also needs them when it starts, and when somebody changes a library.
/// </para>
/// </remarks>
internal sealed class LibraryFolderUpdater
{
    private const string ShortcutExtension = ".mblink";
    private const string LockMarker = "[dontfetchmeta]";

    // An update first lists the libraries and then deletes the stored ones that are not in the list, so another one must not add any
    // in between.
    private static readonly SemaphoreSlim _gate = new(1, 1);

    private readonly ILibraryManager _libraryManager;
    private readonly Lazy<IProviderManager> _providerManager;
    private readonly IItemPersistenceService _persistenceService;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IServerApplicationHost _appHost;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryFolderUpdater"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="persistenceService">The persistence service.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="appHost">The application host.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public LibraryFolderUpdater(
        ILibraryManager libraryManager,
        Lazy<IProviderManager> providerManager,
        IItemPersistenceService persistenceService,
        IServerConfigurationManager configurationManager,
        IServerApplicationHost appHost,
        IFileSystem fileSystem,
        ILogger logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _persistenceService = persistenceService;
        _configurationManager = configurationManager;
        _appHost = appHost;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Sets the values that every folder has that is stored for the first time.
    /// </summary>
    /// <typeparam name="T">The type of the folder.</typeparam>
    /// <param name="path">The path.</param>
    /// <returns>The folder. It is not stored.</returns>
    public T Create<T>(string path)
        where T : Folder, new()
    {
        var info = _fileSystem.GetDirectoryInfo(path);
        var created = _configurationManager.GetMetadataConfiguration().UseFileCreationTimeForDateAdded ? info.CreationTimeUtc : default;
        return new T
        {
            Id = _libraryManager.GetNewItemId(path, typeof(T)),
            Path = path,
            Name = info.Name,
            IsLocked = path.Contains(LockMarker, StringComparison.OrdinalIgnoreCase),
            DateCreated = created == default ? DateTime.UtcNow : created,
            DateModified = info.LastWriteTimeUtc
        };
    }

    /// <summary>
    /// Adds, updates and deletes libraries and their folders, and refreshes their metadata. If this is going on already, it waits.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task UpdateAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await UpdateAllAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsCollections(string path)
        => string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), "collections", StringComparison.OrdinalIgnoreCase);

    private static bool IsAccessible(DirectoryService directoryService, string path)
    {
        try
        {
            return directoryService.IsAccessible(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task UpdateAllAsync(CancellationToken cancellationToken)
    {
        var root = _libraryManager.RootFolder;
        var userRoot = (Folder)_libraryManager.GetUserRootFolder();
        root.Children = null;
        userRoot.Children = null;

        var libraries = ReadLibraries(out var isComplete);
        string[] locations = [root.Path, .. libraries.SelectMany(l => l.Locations).Distinct(StringComparer.Ordinal)];
        var hasNewLocations = !locations.SequenceEqual(root.PhysicalLocationsList, StringComparer.Ordinal);
        root.PhysicalLocationsList = locations;

        // Before what is in them, which refers to them.
        await RefreshAsync(root, hasNewLocations, cancellationToken).ConfigureAwait(false);
        await RefreshAsync(userRoot, false, cancellationToken).ConfigureAwait(false);

        await UpdateFoldersAsync(root, locations[1..], isComplete, cancellationToken).ConfigureAwait(false);
        await UpdateLibrariesAsync(root, userRoot, libraries, cancellationToken).ConfigureAwait(false);

        root.Children = null;
        userRoot.Children = null;
    }

    // Something that is missing here is deleted with everything in it, so an error must not look like a removed folder.
    private List<LibraryFolder> ReadLibraries(out bool isComplete)
    {
        isComplete = true;
        var libraries = new List<LibraryFolder>();
        foreach (var path in _fileSystem.GetDirectoryPaths(_configurationManager.ApplicationPaths.DefaultUserViewsPath))
        {
            CollectionType? type = null;
            var locations = new List<string>();
            foreach (var file in _fileSystem.GetFilePaths(path))
            {
                var extension = Path.GetExtension(file);
                if (extension.Equals(".collection", StringComparison.OrdinalIgnoreCase)
                    && Enum.TryParse<CollectionType>(Path.GetFileNameWithoutExtension(file), true, out var parsed))
                {
                    type ??= parsed;
                }
                else if (extension.Equals(ShortcutExtension, StringComparison.OrdinalIgnoreCase))
                {
                    var location = ReadShortcut(file);
                    if (string.IsNullOrEmpty(location))
                    {
                        isComplete = false;
                    }
                    else if (!locations.Contains(location, StringComparer.Ordinal))
                    {
                        locations.Add(location);
                    }
                }
            }

            libraries.Add(new LibraryFolder(path, type, locations));
        }

        return libraries;
    }

    private string? ReadShortcut(string file)
    {
        try
        {
            if (_fileSystem.ResolveShortcut(file) is { Length: > 0 } target)
            {
                return _appHost.ExpandVirtualPath(target);
            }

            _logger.LogWarning("The shortcut {File} of a library is invalid", file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Error reading the shortcut {File} of a library", file);
        }

        return null;
    }

    private async Task UpdateFoldersAsync(AggregateFolder root, IReadOnlyList<string> locations, bool isComplete, CancellationToken cancellationToken)
    {
        var directoryService = new DirectoryService(_fileSystem);
        var stored = root.Children.Where(c => c is not BasePluginFolder && c.IsFileProtocol).ToList();
        foreach (var path in RemoveNested(locations))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var folder = stored.OfType<Folder>().FirstOrDefault(f => f.GetType() == typeof(Folder) && _fileSystem.AreEqual(f.Path, path));
            if (folder is not null)
            {
                stored.Remove(folder);
            }

            // A network share that is not mounted is an empty folder, or none. The collections are new and empty at first.
            if (!IsCollections(path) && !IsAccessible(directoryService, path))
            {
                _logger.LogWarning("Library folder {Path} is inaccessible or empty, skipping", path);
                continue;
            }

            if (folder is null)
            {
                folder = Create<Folder>(path);
                folder.SetParent(root);
                _libraryManager.CreateItem(folder, root);
            }

            await RefreshAsync(folder, false, cancellationToken).ConfigureAwait(false);
        }

        if (!isComplete)
        {
            return;
        }

        foreach (var removed in stored)
        {
            _logger.LogInformation("Deleting {Path}, which is in no library any more", removed.Path);
            removed.SetParent(null);
            _libraryManager.DeleteItem(removed, new DeleteOptions { DeleteFileLocation = false }, root, false);
        }

        root.Children = null;
    }

    private async Task UpdateLibrariesAsync(AggregateFolder root, Folder userRoot, IReadOnlyList<LibraryFolder> libraries, CancellationToken cancellationToken)
    {
        var rootFolders = root.Children.OfType<Folder>().ToList();
        var stored = userRoot.Children.OfType<CollectionFolder>().ToList();
        foreach (var (path, type, locations) in libraries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string[] physicalLocations = [path, .. locations];
            var folderIds = locations.Select(FindFolder).OfType<Folder>().Select(f => f.Id).Distinct().ToArray();

            // By path, because the ID depends on settings that can have changed since the library was created.
            var library = stored.Find(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
            var isNew = library is null;
            library ??= Create<CollectionFolder>(path);
            stored.Remove(library);

            var hasChanged = library.CollectionType != type
                || !library.PhysicalLocationsList.SequenceEqual(physicalLocations, StringComparer.Ordinal)
                || !library.PhysicalFolderIds.SequenceEqual(folderIds);
            library.CollectionType = type;
            library.PhysicalLocationsList = physicalLocations;
            library.PhysicalFolderIds = folderIds;
            if (isNew)
            {
                library.SetParent(userRoot);
                _libraryManager.CreateItem(library, userRoot);
            }

            // Whoever asks for it by ID has to get this instance.
            _libraryManager.RegisterItem(library);
            await RefreshAsync(library, hasChanged && !isNew, cancellationToken).ConfigureAwait(false);
        }

        if (stored.Count > 0)
        {
            _persistenceService.DeleteItem(stored.Select(l => l.Id).ToArray());
            foreach (var removed in stored)
            {
                _logger.LogInformation("Deleted library {Name}, whose folder {Path} is gone", removed.Name, removed.Path);
                _libraryManager.UnregisterItem(removed.Id);
            }
        }

        // A folder in that of another library is not below the root, but is stored by the scanner.
        Folder? FindFolder(string path)
            => rootFolders.Find(f => _fileSystem.AreEqual(f.Path, path)) ?? _libraryManager.FindByPath(path, true) as Folder;
    }

    private Task RefreshAsync(Folder folder, bool forceSave, CancellationToken cancellationToken)
        => _providerManager.Value.RefreshSingleItem(
            folder,
            new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { ForceSave = forceSave },
            cancellationToken);

    // If \\server\movies is there, \\server\movies\action is a part of it.
    private List<string> RemoveNested(IReadOnlyList<string> paths)
    {
        var distinct = paths.Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.Ordinal).ToList();
        return distinct.Where(p => !distinct.Exists(other => _fileSystem.ContainsSubPath(other, p))).ToList();
    }

    private sealed record LibraryFolder(string Path, CollectionType? Type, IReadOnlyList<string> Locations);
}
