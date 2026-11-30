using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library.Search;
using Jellyfin.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using Jellyfin.Server.Implementations.Tests.Item;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Library;

/// <summary>
/// Covers what <see cref="SqlSearchProvider"/> returns for a version group merged across two
/// libraries: the primary represents the group wherever it is visible, and the version stands in
/// for it for a user who cannot open the library the primary lives in.
/// </summary>
public sealed class SqlSearchProviderTests : SqliteDbTestFixture
{
    private static readonly Guid _movieLibraryId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _movie4KLibraryId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid _primaryId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid _versionId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    // A movie nested one folder below the library, so only its AncestorIds rows reach the library.
    private static readonly Guid _franchiseFolderId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
    private static readonly Guid _nestedMovieId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

    private readonly QueryPlanRecorder _recorder;
    private readonly SqlSearchProvider _provider;
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly User _user = new("test", "auth-provider", "reset-provider");

    public SqlSearchProviderTests()
        : this(new QueryPlanRecorder())
    {
    }

    private SqlSearchProviderTests(QueryPlanRecorder recorder)
        : base(recorder)
    {
        _recorder = recorder;
        var itemTypeLookup = new ItemTypeLookup();
        var movieTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie]!;
        var folderTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder]!;

        using (var context = CreateDbContext())
        {
            context.Users.Add(_user);
            context.BaseItems.Add(CreateLibrary(_movieLibraryId, folderTypeName, "Movies", "/movies"));
            context.BaseItems.Add(CreateLibrary(_movie4KLibraryId, folderTypeName, "Movies-4K", "/movies-4k"));
            context.BaseItems.Add(CreateMovie(_primaryId, movieTypeName, _movie4KLibraryId, null));
            context.BaseItems.Add(CreateMovie(_versionId, movieTypeName, _movieLibraryId, _primaryId));
            context.BaseItems.Add(CreateLibrary(_franchiseFolderId, folderTypeName, "Franchise", "/movies/franchise"));
            var nestedMovie = CreateMovie(_nestedMovieId, movieTypeName, _movieLibraryId, null);
            nestedMovie.Name = "Moana";
            nestedMovie.CleanName = "moana";
            nestedMovie.SortName = "Moana";
            nestedMovie.ParentId = _franchiseFolderId;
            context.BaseItems.Add(nestedMovie);
            context.AncestorIds.Add(new AncestorId { ItemId = _nestedMovieId, ParentItemId = _franchiseFolderId, Item = null!, ParentItem = null! });
            context.AncestorIds.Add(new AncestorId { ItemId = _nestedMovieId, ParentItemId = _movieLibraryId, Item = null!, ParentItem = null! });
            context.SaveChanges();
        }

        var userManager = new Mock<IUserManager>();
        userManager.Setup(u => u.GetUserById(_user.Id)).Returns(_user);

        var serverConfigurationManager = new Mock<IServerConfigurationManager>();
        serverConfigurationManager.Setup(scm => scm.Configuration)
            .Returns(new ServerConfiguration());

        _provider = new SqlSearchProvider(
            CreateDbContextFactory(),
            itemTypeLookup,
            _libraryManager.Object,
            userManager.Object,
            CreateBaseItemRepository(itemTypeLookup),
            serverConfigurationManager.Object);
    }

    [Fact]
    public async Task SearchAsync_UserWithoutThePrimarysLibrary_FindsTheVersion()
    {
        RestrictUserTo(_movieLibraryId);

        var hits = await SearchAsync().ConfigureAwait(true);

        Assert.Equal([_versionId], hits);
    }

    [Fact]
    public async Task SearchAsync_UserWithBothLibraries_FindsThePrimaryOnce()
    {
        RestrictUserTo(_movieLibraryId, _movie4KLibraryId);

        var hits = await SearchAsync().ConfigureAwait(true);

        Assert.Equal([_primaryId], hits);
    }

    [Fact]
    public async Task SearchAsync_WithParent_FindsItemsNestedBelowIt()
    {
        RestrictUserTo(_movieLibraryId);

        Assert.Equal([_nestedMovieId], await SearchAsync("moana", _movieLibraryId).ConfigureAwait(true));
        Assert.Equal([_nestedMovieId], await SearchAsync("moana", _franchiseFolderId).ConfigureAwait(true));
        Assert.Empty(await SearchAsync("moana", _movie4KLibraryId).ConfigureAwait(true));
    }

    [Fact]
    public async Task SearchAsync_WithParent_SeeksDescendantsByParent()
    {
        RestrictUserTo(_movieLibraryId);
        _recorder.Commands.Clear();

        await SearchAsync("moana", _franchiseFolderId).ConfigureAwait(true);

        var query = Assert.Single(_recorder.Commands, c => c.Sql.Contains("\"AncestorIds\"", StringComparison.Ordinal));
        // The ParentId alternative keeps BaseItems as the driver; the descendants become a list built once, not a per-row probe.
        var plan = Explain(query);
        Assert.Contains(plan, line => line.Contains("COVERING INDEX IX_AncestorIds_ParentItemId_ItemId (ParentItemId=?)", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("sqlite_autoindex_AncestorIds_1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchAsync_VersionGroup_SameResultWithAndWithoutContentRestrictions(bool restricted)
    {
        _user.SetPermission(PermissionKind.EnableAllFolders, !restricted);
        _provider.ChunkedSearchNameThreshold = -1;

        RestrictUserTo(_movieLibraryId);
        Assert.Equal([_versionId], await SearchAsync().ConfigureAwait(true));

        RestrictUserTo(_movieLibraryId, _movie4KLibraryId);
        Assert.Equal([_primaryId], await SearchAsync().ConfigureAwait(true));

        RestrictUserTo(_movieLibraryId);
        Assert.Equal([_nestedMovieId], await SearchAsync("moana", _franchiseFolderId).ConfigureAwait(true));
        Assert.Empty(await SearchAsync("moana", _movie4KLibraryId).ConfigureAwait(true));
    }

    [Fact]
    public async Task SearchAsync_AllowedTags_FindsVisibleItemsPastTheFirstChunk()
    {
        // 1500 candidates and only every 400th is tagged, so the visible ones sit in the first,
        // second and third chunk the restricted search reads.
        var visible = SeedTaggedMovies(1500, 400, "kids");
        _user.SetPreference(PreferenceKind.AllowedTags, ["kids"]);
        _provider.ChunkedSearchNameThreshold = -1;
        RestrictUserTo(_movieLibraryId);

        var hits = await SearchAsync("zeta", limit: 3).ConfigureAwait(true);

        Assert.Equal(visible.Take(3), hits);
    }

    [Fact]
    public async Task SearchAsync_AllowedTags_ReturnsFewerThanTheLimitWhenFewAreVisible()
    {
        var visible = SeedTaggedMovies(1500, 400, "kids");
        _user.SetPreference(PreferenceKind.AllowedTags, ["kids"]);
        _provider.ChunkedSearchNameThreshold = -1;
        RestrictUserTo(_movieLibraryId);

        var hits = await SearchAsync("zeta", limit: 10).ConfigureAwait(true);

        Assert.Equal(visible, hits);
    }

    [Fact]
    public async Task SearchAsync_AllowedTags_KeepsTheScoreOrder()
    {
        SeedTaggedMovies(1500, 400, "kids");
        var exact = SeedMovie("Zeta", "kids");
        _user.SetPreference(PreferenceKind.AllowedTags, ["kids"]);
        _provider.ChunkedSearchNameThreshold = -1;
        RestrictUserTo(_movieLibraryId);

        var hits = await SearchAsync("zeta", limit: 2).ConfigureAwait(true);

        Assert.Equal(exact, hits[0]);
        Assert.Equal(2, hits.Count);
    }

    /// <summary>
    /// Adds <paramref name="count"/> movies named "Zeta n" and tags every <paramref name="every"/>th one.
    /// </summary>
    /// <returns>The ids of the tagged movies, in the order the search ranks them.</returns>
    private List<Guid> SeedTaggedMovies(int count, int every, string tag)
    {
        var itemTypeLookup = new ItemTypeLookup();
        var movieTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie]!;
        using var context = CreateDbContext();
        var tagValue = new ItemValue { ItemValueId = Guid.NewGuid(), Type = ItemValueType.Tags, Value = tag, CleanValue = tag };
        context.ItemValues.Add(tagValue);
        var tagged = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            var movie = CreateMovie(Guid.NewGuid(), movieTypeName, _movieLibraryId, null);
            movie.Name = "Zeta " + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            movie.CleanName = movie.Name.ToLowerInvariant();
            movie.SortName = movie.Name;
            context.BaseItems.Add(movie);
            if (i % every == every - 1)
            {
                context.ItemValuesMap.Add(new ItemValueMap { ItemId = movie.Id, ItemValueId = tagValue.ItemValueId, Item = null!, ItemValue = null! });
                tagged.Add(movie.Id);
            }
        }

        context.SaveChanges();

        // Every "zeta n" scores as a word prefix, so the search ranks them by id.
        return tagged.OrderBy(id => id.ToString("D").ToUpperInvariant(), StringComparer.Ordinal).ToList();
    }

    private Guid SeedMovie(string name, string tag)
    {
        var itemTypeLookup = new ItemTypeLookup();
        using var context = CreateDbContext();
        var movie = CreateMovie(Guid.NewGuid(), itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie]!, _movieLibraryId, null);
        movie.Name = name;
        movie.CleanName = name.ToLowerInvariant();
        movie.SortName = name;
        context.BaseItems.Add(movie);
        var tagValue = context.ItemValues.Single(v => v.Type == ItemValueType.Tags && v.CleanValue == tag);
        context.ItemValuesMap.Add(new ItemValueMap { ItemId = movie.Id, ItemValueId = tagValue.ItemValueId, Item = null!, ItemValue = null! });
        context.SaveChanges();
        return movie.Id;
    }

    private void RestrictUserTo(params Guid[] libraryIds)
    {
        _libraryManager
            .Setup(l => l.ConfigureUserAccess(It.IsAny<InternalItemsQuery>(), It.IsAny<User>()))
            .Callback<InternalItemsQuery, User>((query, _) => query.TopParentIds = libraryIds);
    }

    private async Task<List<Guid>> SearchAsync(string searchTerm = "coco", Guid? parentId = null, int limit = 10)
    {
        var results = await _provider.SearchAsync(
            new SearchProviderQuery { SearchTerm = searchTerm, UserId = _user.Id, ParentId = parentId, Limit = limit },
            CancellationToken.None).ConfigureAwait(false);

        return results.Select(r => r.ItemId).ToList();
    }

    private static BaseItemEntity CreateLibrary(Guid id, string typeName, string name, string path)
        => new()
        {
            Id = id,
            Type = typeName,
            Name = name,
            Path = path,
            IsFolder = true
        };

    private static BaseItemEntity CreateMovie(Guid id, string typeName, Guid libraryId, Guid? primaryVersionId)
        => new()
        {
            Id = id,
            Type = typeName,
            Name = "Coco",
            CleanName = "coco",
            SortName = "Coco",
            MediaType = "Video",
            IsMovie = true,
            IsFolder = false,
            IsVirtualItem = false,
            ParentId = libraryId,
            TopParentId = libraryId,
            PresentationUniqueKey = (primaryVersionId ?? id).ToString("N"),
            PrimaryVersionId = primaryVersionId
        };

    private string[] Explain(RecordedCommand query)
    {
        using var context = CreateDbContext();
        return QueryPlanRecorder.Explain(context, query);
    }
}
