#nullable disable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;

namespace MediaBrowser.Controller.Persistence;

/// <summary>
/// Provides an interface to implement an Item repository.
/// </summary>
public interface IItemRepository
{
    /// <summary>
    /// Retrieves the item.
    /// </summary>
    /// <param name="id">The id.</param>
    /// <returns>BaseItem.</returns>
    BaseItem RetrieveItem(Guid id);

    /// <summary>
    /// Gets the items.
    /// </summary>
    /// <param name="filter">The query.</param>
    /// <returns>QueryResult&lt;BaseItem&gt;.</returns>
    QueryResult<BaseItem> GetItems(InternalItemsQuery filter);

    /// <summary>
    /// Gets the item ids list.
    /// </summary>
    /// <param name="filter">The query.</param>
    /// <returns>List&lt;Guid&gt;.</returns>
    IReadOnlyList<Guid> GetItemIdsList(InternalItemsQuery filter);

    /// <summary>
    /// Gets the item list.
    /// </summary>
    /// <param name="filter">The query.</param>
    /// <returns>List&lt;BaseItem&gt;.</returns>
    IReadOnlyList<BaseItem> GetItemList(InternalItemsQuery filter);

    /// <summary>
    /// Gets the item list. Used mainly by the Latest api endpoint.
    /// </summary>
    /// <param name="filter">The query.</param>
    /// <param name="collectionType">Collection Type.</param>
    /// <returns>List&lt;BaseItem&gt;.</returns>
    IReadOnlyList<BaseItem> GetLatestItemList(InternalItemsQuery filter, CollectionType collectionType);

    /// <summary>
    /// Checks if an item has been persisted to the database.
    /// </summary>
    /// <param name="id">The id to check.</param>
    /// <returns>True if the item exists, otherwise false.</returns>
    Task<bool> ItemExistsAsync(Guid id);

    /// <summary>
    /// Gets genres with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The genres and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetGenres(InternalItemsQuery filter);

    /// <summary>
    /// Gets music genres with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The music genres and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetMusicGenres(InternalItemsQuery filter);

    /// <summary>
    /// Gets studios with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The studios and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetStudios(InternalItemsQuery filter);

    /// <summary>
    /// Gets artists with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The artists and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetArtists(InternalItemsQuery filter);

    /// <summary>
    /// Gets album artists with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The album artists and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetAlbumArtists(InternalItemsQuery filter);

    /// <summary>
    /// Gets all artists with item counts.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>All artists and their item counts.</returns>
    QueryResult<(BaseItem Item, ItemCounts ItemCounts)> GetAllArtists(InternalItemsQuery filter);

    /// <summary>
    /// Gets all music genre names.
    /// </summary>
    /// <returns>The list of music genre names.</returns>
    IReadOnlyList<string> GetMusicGenreNames();

    /// <summary>
    /// Gets all studio names.
    /// </summary>
    /// <returns>The list of studio names.</returns>
    IReadOnlyList<string> GetStudioNames();

    /// <summary>
    /// Gets all genre names.
    /// </summary>
    /// <returns>The list of genre names.</returns>
    IReadOnlyList<string> GetGenreNames();

    /// <summary>
    /// Gets all language codes of the matching base items and the provided stream type.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <param name="mediaStreamType">The type of the media stream.</param>
    /// <returns>List of language codes.</returns>
    public IReadOnlyList<string> GetMediaStreamLanguages(InternalItemsQuery filter, MediaStreamType mediaStreamType);

    /// <summary>
    /// Gets all distinct tags of the matching base items.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The list of tags.</returns>
    IReadOnlyList<string> GetTagNames(InternalItemsQuery filter);

    /// <summary>
    /// Gets all artist names.
    /// </summary>
    /// <returns>The list of artist names.</returns>
    IReadOnlyList<string> GetAllArtistNames();

    /// <summary>
    /// Gets legacy query filters aggregated from the database.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>Aggregated filter values.</returns>
    QueryFiltersLegacy GetQueryFiltersLegacy(InternalItemsQuery filter);

    /// <summary>
    /// Gets the distinct, sorted production years of the matching items.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The production years.</returns>
    IReadOnlyList<int> GetYears(InternalItemsQuery filter);

    /// <summary>
    /// Gets the distinct, sorted official ratings of the matching items.
    /// </summary>
    /// <param name="filter">The query filter.</param>
    /// <returns>The official ratings.</returns>
    IReadOnlyList<string> GetOfficialRatings(InternalItemsQuery filter);

    /// <summary>
    /// Gets whether all children of the requested item have been played.
    /// </summary>
    /// <param name="user">The user to check against.</param>
    /// <param name="id">The top item id to check.</param>
    /// <param name="recursive">Whether the check should be done recursively.</param>
    /// <returns>A value indicating whether all children have been played.</returns>
    bool GetIsPlayed(User user, Guid id, bool recursive);

    /// <summary>
    /// Gets the media files of a library, including those of extras, alternate versions and the additional parts of stacked
    /// videos. Folders that only group items, such as a series, are not included.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="scope">Limits the files to a folder, or <c>null</c> for all. Nothing in it is missing, but there can be a few files from elsewhere.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files.</returns>
    IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, FolderScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Gets what the database knows about the containers of a library, such as its series and albums.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="scope">Limits the containers to a folder, or <c>null</c> for all, also those without a folder. Nothing in it is missing,
    /// but there can be a few containers from elsewhere.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The containers.</returns>
    Task<IReadOnlyList<KnownFolder>> GetKnownFoldersAsync(Guid libraryId, FolderScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the items that only exist because others name them, such as genres, and that were never refreshed successfully.
    /// </summary>
    /// <param name="types">The types of the items.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The IDs of the items.</returns>
    Task<IReadOnlyList<Guid>> GetNeverRefreshedNamesAsync(IReadOnlyCollection<BaseItemKind> types, CancellationToken cancellationToken);

    /// <summary>
    /// Gets where all folders of the server are, with a fixed number of queries.
    /// </summary>
    /// <param name="libraryId">The ID of the library that the scan is about. The result tells which folders are in it.</param>
    /// <returns>The folders.</returns>
    IReadOnlyList<KnownItem> GetKnownFolderItems(Guid libraryId);

    /// <summary>
    /// Gets where everything in a library is that is not a folder, with one query.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="scope">Limits the items to a folder, or <c>null</c> for all, also those without a file. Nothing in it is missing, but
    /// there can be a few items from elsewhere.</param>
    /// <returns>The items.</returns>
    IReadOnlyList<KnownItem> GetKnownFileItems(Guid libraryId, FolderScope scope);

    /// <summary>
    /// Gets where everything is that belongs to some items, such as their extras, wherever that is.
    /// </summary>
    /// <param name="ownerIds">The IDs of the items.</param>
    /// <returns>What belongs to them.</returns>
    IReadOnlyList<KnownItem> GetKnownOwnedItems(IReadOnlyCollection<Guid> ownerIds);

    /// <summary>
    /// Gets what is directly in some folders. This includes the episodes of a season, even if they are in another folder.
    /// </summary>
    /// <param name="folderIds">The IDs of the folders.</param>
    /// <returns>The items.</returns>
    IReadOnlyList<KnownItem> GetKnownChildren(IReadOnlyList<Guid> folderIds);

    /// <summary>
    /// Gets the items with one of the given paths, whichever library and item they belong to.
    /// </summary>
    /// <param name="paths">The paths.</param>
    /// <returns>The items.</returns>
    IReadOnlyList<BaseItem> GetItemsByPath(IReadOnlyList<string> paths);

    /// <summary>
    /// Gets the folders of a library that no item with a file is in, such as a series without episodes. Playlists and
    /// collections are not included, because their items are somewhere else.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <returns>The folders.</returns>
    IReadOnlyList<BaseItem> GetEmptyFolders(Guid libraryId);

    /// <summary>
    /// Gets which of some names items still have, such as the genres of movies.
    /// </summary>
    /// <param name="kind">What the names stand for: genres, music genres, studios, artists or persons.</param>
    /// <param name="names">The names.</param>
    /// <returns>Those that are used, as the items spell them. Differences such as upper and lower case do not matter.</returns>
    IReadOnlyList<string> GetUsedNames(BaseItemKind kind, IReadOnlyCollection<string> names);

    /// <summary>
    /// Gets the movies that belong to a collection according to their metadata, without loading any movies.
    /// </summary>
    /// <param name="collectionName">The name of the collection.</param>
    /// <param name="folderIds">The IDs of the folders that the movies have to be in, at any depth.</param>
    /// <returns>The IDs of the movies. Other versions of a movie are not included.</returns>
    IReadOnlyList<Guid> GetMoviesOfCollection(string collectionName, IReadOnlyList<Guid> folderIds);

    /// <summary>
    /// Writes a plan of the library scanner in one transaction: either all of it or nothing.
    /// </summary>
    /// <remarks>
    /// Items are written in the order of the plan, then items are deleted, then the data that users left on deleted items
    /// is handed to the new items and the heirs with the same keys. The number of queries does not depend on the number of items.
    /// If a folder is put somewhere else, everything in it goes with it, also what the plan does not have.
    /// </remarks>
    /// <param name="plan">The plan. The user data of its items is replaced with what is stored.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The IDs of the playlists and collections that had one of the replaced items. Only the database has their new links.</returns>
    Task<IReadOnlyList<Guid>> ApplyPersistencePlanAsync(PersistencePlan plan, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the date that items were last saved, without changing anything else about them.
    /// </summary>
    /// <param name="itemIds">The IDs of the items.</param>
    /// <param name="dateLastSaved">The date, in UTC.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    Task UpdateDateLastSavedAsync(IReadOnlyList<Guid> itemIds, DateTime dateLastSaved, CancellationToken cancellationToken);
}
