using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library.Search;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Tests.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Library;

/// <summary>
/// Covers which external search results survive <see cref="SearchManager"/>'s user access filter,
/// in particular media a provider created outside every library.
/// </summary>
public sealed class SearchManagerAccessFilterTests : SqliteDbTestFixture
{
    private static readonly Guid _openLibraryId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _hiddenLibraryId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid _openMovieId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid _hiddenMovieId = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid _libraryFreeMovieId = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly Guid _libraryFreeSeriesId = Guid.Parse("10000000-0000-0000-0000-000000000004");
    private static readonly Guid _libraryFreeEpisodeId = Guid.Parse("10000000-0000-0000-0000-000000000005");
    private static readonly Guid _libraryFreeFolderId = Guid.Parse("10000000-0000-0000-0000-000000000006");
    private static readonly Guid _strayHiddenMovieId = Guid.Parse("10000000-0000-0000-0000-000000000007");
    private static readonly Guid _libraryFreeAdultMovieId = Guid.Parse("10000000-0000-0000-0000-000000000008");
    private static readonly Guid _libraryFreeExtraId = Guid.Parse("10000000-0000-0000-0000-000000000009");

    private readonly SearchManager _searchManager;
    private readonly FakeExternalProvider _provider = new();
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly User _user = new("test", "auth-provider", "reset-provider");

    public SearchManagerAccessFilterTests()
    {
        var itemTypeLookup = new ItemTypeLookup();
        var movie = itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie];
        var series = itemTypeLookup.BaseItemKindNames[BaseItemKind.Series];
        var episode = itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode];
        var folder = itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder];

        using (var context = CreateDbContext())
        {
            context.Users.Add(_user);
            context.BaseItems.Add(CreateLibrary(_openLibraryId, folder));
            context.BaseItems.Add(CreateLibrary(_hiddenLibraryId, folder));
            context.BaseItems.Add(CreateItem(_openMovieId, movie, _openLibraryId));
            context.BaseItems.Add(CreateItem(_hiddenMovieId, movie, _hiddenLibraryId));
            context.BaseItems.Add(CreateItem(_libraryFreeMovieId, movie, null));
            context.BaseItems.Add(CreateItem(_libraryFreeSeriesId, series, null, isFolder: true));
            var episodeEntity = CreateItem(_libraryFreeEpisodeId, episode, null);
            episodeEntity.ParentId = _libraryFreeSeriesId;
            episodeEntity.SeriesId = _libraryFreeSeriesId;
            context.BaseItems.Add(episodeEntity);
            context.AncestorIds.Add(new AncestorId { ItemId = _libraryFreeEpisodeId, ParentItemId = _libraryFreeSeriesId, Item = null!, ParentItem = null! });

            // Not a media kind: library-free, but must not slip through.
            context.BaseItems.Add(CreateItem(_libraryFreeFolderId, folder, null, isFolder: true));

            // Lost its TopParentId but still sits below a library the user cannot open.
            var stray = CreateItem(_strayHiddenMovieId, movie, null);
            stray.ParentId = _hiddenLibraryId;
            context.BaseItems.Add(stray);
            context.AncestorIds.Add(new AncestorId { ItemId = _strayHiddenMovieId, ParentItemId = _hiddenLibraryId, Item = null!, ParentItem = null! });

            var adult = CreateItem(_libraryFreeAdultMovieId, movie, null);
            adult.InheritedParentalRatingValue = 18;
            context.BaseItems.Add(adult);

            var extra = CreateItem(_libraryFreeExtraId, movie, null);
            extra.OwnerId = _hiddenMovieId;
            context.BaseItems.Add(extra);
            context.SaveChanges();
        }

        _libraryManager
            .Setup(l => l.ConfigureUserAccess(It.IsAny<InternalItemsQuery>(), It.IsAny<User>()))
            .Callback<InternalItemsQuery, User>((query, _) => query.TopParentIds = [_openLibraryId]);

        var userManager = new Mock<IUserManager>();
        userManager.Setup(u => u.GetUserById(_user.Id)).Returns(_user);

        _searchManager = new SearchManager(
            _libraryManager.Object,
            userManager.Object,
            CreateDbContextFactory(),
            CreateBaseItemRepository(itemTypeLookup),
            itemTypeLookup,
            NullLogger<SearchManager>.Instance);
        _searchManager.AddParts([_provider]);
    }

    [Fact]
    public async Task GetSearchResultsAsync_LibraryFreeMedia_IsKept()
    {
        var ids = await SearchAsync(_openMovieId, _libraryFreeMovieId, _libraryFreeSeriesId, _libraryFreeEpisodeId).ConfigureAwait(true);

        Assert.Equal(
            new[] { _openMovieId, _libraryFreeMovieId, _libraryFreeSeriesId, _libraryFreeEpisodeId }.Order(),
            ids.Order());
    }

    [Fact]
    public async Task GetSearchResultsAsync_HiddenLibraryItem_IsDropped()
    {
        var ids = await SearchAsync(_openMovieId, _hiddenMovieId).ConfigureAwait(true);

        Assert.Equal([_openMovieId], ids);
    }

    [Fact]
    public async Task GetSearchResultsAsync_LibraryFreeNonMediaItem_IsDropped()
    {
        var ids = await SearchAsync(_openMovieId, _libraryFreeFolderId).ConfigureAwait(true);

        Assert.Equal([_openMovieId], ids);
    }

    [Fact]
    public async Task GetSearchResultsAsync_ItemBelowHiddenLibraryWithoutTopParent_IsDropped()
    {
        var ids = await SearchAsync(_openMovieId, _strayHiddenMovieId).ConfigureAwait(true);

        Assert.Equal([_openMovieId], ids);
    }

    [Fact]
    public async Task GetSearchResultsAsync_LibraryFreeOwnedItem_IsDropped()
    {
        var ids = await SearchAsync(_openMovieId, _libraryFreeExtraId).ConfigureAwait(true);

        Assert.Equal([_openMovieId], ids);
    }

    [Fact]
    public async Task GetSearchResultsAsync_LibraryFreeItemAboveParentalRating_IsDropped()
    {
        _user.MaxParentalRatingScore = 10;

        var ids = await SearchAsync(_libraryFreeMovieId, _libraryFreeAdultMovieId).ConfigureAwait(true);

        Assert.Equal([_libraryFreeMovieId], ids);
    }

    [Fact]
    public async Task GetSearchResultsAsync_ScopedToParent_DropsLibraryFreeMedia()
    {
        var ids = await SearchInParentAsync(_openLibraryId, _openMovieId, _libraryFreeMovieId).ConfigureAwait(true);

        Assert.Equal([_openMovieId], ids);
    }

    private Task<List<Guid>> SearchAsync(params Guid[] providerResults)
        => SearchInParentAsync(null, providerResults);

    private async Task<List<Guid>> SearchInParentAsync(Guid? parentId, params Guid[] providerResults)
    {
        _provider.Results = providerResults;
        var results = await _searchManager.GetSearchResultsAsync(
            new SearchProviderQuery { SearchTerm = "coco", UserId = _user.Id, ParentId = parentId, Limit = 10 },
            CancellationToken.None).ConfigureAwait(false);

        return results.Select(r => r.ItemId).ToList();
    }

    // A library is its own top parent.
    private static BaseItemEntity CreateLibrary(Guid id, string typeName)
    {
        var library = CreateItem(id, typeName, null, isFolder: true);
        library.TopParentId = id;
        return library;
    }

    private static BaseItemEntity CreateItem(Guid id, string typeName, Guid? libraryId, bool isFolder = false)
        => new()
        {
            Id = id,
            Type = typeName,
            Name = "Coco",
            CleanName = "coco",
            SortName = "Coco",
            IsFolder = isFolder,
            IsVirtualItem = false,
            ParentId = libraryId,
            TopParentId = libraryId,
            PresentationUniqueKey = id.ToString("N")
        };

    private sealed class FakeExternalProvider : IExternalSearchProvider
    {
        public IReadOnlyList<Guid> Results { get; set; } = [];

        public string Name => "Fake";

        public MetadataPluginType Type => MetadataPluginType.SearchProvider;

        public int Priority => 0;

        public bool CanSearch(SearchProviderQuery query) => true;

        public async IAsyncEnumerable<SearchResult> SearchAsync(
            SearchProviderQuery query,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var id in Results)
            {
                yield return new SearchResult(id, 1f);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        Task<IReadOnlyList<SearchResult>> ISearchProvider.SearchAsync(SearchProviderQuery query, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<SearchResult>>(Results.Select(id => new SearchResult(id, 1f)).ToList());
    }
}
