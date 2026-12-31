using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library.Search;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class SearchManagerTests
{
    [Fact]
    public async Task GetSearchHintsAsync_StartIndex_ReturnsTheFollowingPage()
    {
        var results = Enumerable.Range(0, 5).Select(_ => new SearchResult(Guid.NewGuid(), 1f)).ToArray();
        var provider = new Mock<IInternalSearchProvider>();
        provider.Setup(p => p.CanSearch(It.IsAny<SearchProviderQuery>())).Returns(true);
        provider.Setup(p => p.SearchAsync(It.IsAny<SearchProviderQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SearchProviderQuery query, CancellationToken _) => results.Take(query.Limit ?? results.Length).ToArray());

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns((InternalItemsQuery query) => query.ItemIds.Reverse().Select(id => new Movie { Id = id }).ToArray());

        var searchManager = new SearchManager(
            libraryManager.Object,
            Mock.Of<IUserManager>(),
            Mock.Of<IDbContextFactory<JellyfinDbContext>>(),
            Mock.Of<IItemQueryHelpers>(),
            NullLogger<SearchManager>.Instance);
        searchManager.AddParts([provider.Object]);

        // Equal scores keep the order the items were loaded in, so compare the pages as sets.
        async Task AssertPage(int? startIndex, int? limit, System.Range expected)
        {
            var hints = await searchManager.GetSearchHintsAsync(new SearchQuery { SearchTerm = "movie", StartIndex = startIndex, Limit = limit });
            Assert.Equal(results[expected].Select(r => r.ItemId).ToHashSet(), hints.Items.Select(hint => hint.Item.Id).ToHashSet());
        }

        await AssertPage(null, 2, ..2);
        await AssertPage(2, 2, 2..4);
        await AssertPage(4, 2, 4..);
        await AssertPage(6, 2, ..0);
        await AssertPage(2, null, 2..);
    }
}
