using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// Derives IDs from path and type the way the server always did, unless something else has that ID already.
/// </summary>
/// <remarks>
/// An item keeps its ID when it is moved, so a new file in its old place cannot have the same one.
/// </remarks>
internal sealed class ItemIdGenerator : IItemIdGenerator
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemIdGenerator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to work out IDs.</param>
    public ItemIdGenerator(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <inheritdoc />
    public Guid Create() => Guid.NewGuid();

    /// <inheritdoc />
    public Guid Create(string key, Type type, Func<Guid, bool> isUsed)
    {
        ArgumentNullException.ThrowIfNull(isUsed);

        var id = _libraryManager.GetNewItemId(key, type);
        return isUsed(id) ? Create() : id;
    }

    /// <inheritdoc />
    public Guid GetPartId(string path) => _libraryManager.GetNewItemId(path, typeof(Video));

    /// <inheritdoc />
    public Guid GetLibraryFolderId(string path) => _libraryManager.GetNewItemId(path, typeof(Folder));

    /// <inheritdoc />
    public Guid GetNameId<T>(string name)
        where T : BaseItem
    {
        var type = typeof(T);
        return
            type == typeof(Person) ? _libraryManager.GetPersonId(name) :
            type == typeof(Genre) ? _libraryManager.GetGenreId(name) :
            type == typeof(MusicGenre) ? _libraryManager.GetMusicGenreId(name) :
            type == typeof(Studio) ? _libraryManager.GetStudioId(name) :
            type == typeof(MusicArtist) ? _libraryManager.GetArtistId(name) :
            throw new NotSupportedException($"{type.Name} is not found by its name.");
    }
}
