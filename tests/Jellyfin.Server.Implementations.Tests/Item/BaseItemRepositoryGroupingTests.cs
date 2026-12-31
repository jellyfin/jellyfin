using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Item;

public abstract class BaseItemRepositoryGroupingTests : DbTestFixture
{
    private static readonly Guid _movieLibraryId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _movie4KLibraryId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly BaseItemRepository _repository;
    private readonly string _movieTypeName;
    private readonly string _boxSetTypeName;
    private readonly string _folderTypeName;

    protected BaseItemRepositoryGroupingTests(TestDatabase database)
        : base(database)
    {
        var itemTypeLookup = new ItemTypeLookup();
        _movieTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.Movie];
        _boxSetTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.BoxSet];
        _folderTypeName = itemTypeLookup.BaseItemKindNames[BaseItemKind.Folder];

        _repository = CreateBaseItemRepository(itemTypeLookup);
    }

    [Fact]
    public void GetItemList_VersionGroup_ReturnsPrimaryVersion()
    {
        // The alternate version sorts before the primary by id, so a plain Min(Id) per
        // presentation key would wrongly pick the alternate as the group representative.
        var primaryId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        var alternateId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var presentationKey = primaryId.ToString("N");

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateMovieEntity(primaryId, "Movie", presentationKey, null));
            ctx.BaseItems.Add(CreateMovieEntity(alternateId, "Movie - 1080p", presentationKey, primaryId));
            ctx.SaveChanges();
        }

        var result = _repository.GetItemList(CreateQuery());

        var item = Assert.Single(result);
        Assert.Equal(primaryId, item.Id);
    }

    [Fact]
    public void GetItemList_GroupWithoutPrimary_FallsBackToMinId()
    {
        var firstId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var secondId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        var otherPrimaryId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var presentationKey = otherPrimaryId.ToString("N");

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateMovieEntity(firstId, "Movie", presentationKey, otherPrimaryId));
            ctx.BaseItems.Add(CreateMovieEntity(secondId, "Movie - 4K", presentationKey, otherPrimaryId));
            ctx.SaveChanges();
        }

        var result = _repository.GetItemList(CreateQuery());

        var item = Assert.Single(result);
        Assert.Equal(firstId, item.Id);
    }

    [Fact]
    public void GetItemList_BoxSetCollapse_NonNestedShowsEachBoxSet()
    {
        // Two independent collections, no nesting: the fast (non-materialized) path must keep both.
        var boxSetA = Guid.NewGuid();
        var boxSetC = Guid.NewGuid();
        var m1 = Guid.NewGuid();
        var m2 = Guid.NewGuid();
        var m3 = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(boxSetA, "Collection A"));
            ctx.BaseItems.Add(CreateBoxSetEntity(boxSetC, "Collection C"));
            ctx.BaseItems.Add(CreateMovie(m1));
            ctx.BaseItems.Add(CreateMovie(m2));
            ctx.BaseItems.Add(CreateMovie(m3));
            AddManualLink(ctx, boxSetA, m1);
            AddManualLink(ctx, boxSetA, m2);
            AddManualLink(ctx, boxSetC, m3);
            ctx.SaveChanges();
        }

        var ids = _repository.GetItemList(CreateCollapseQuery()).Select(i => i.Id).ToHashSet();

        Assert.Equal(new HashSet<Guid> { boxSetA, boxSetC }, ids);
    }

    [Fact]
    public void GetItemList_BoxSetCollapse_KeepsMoviesNotInAnyBoxSet()
    {
        var boxSetA = Guid.NewGuid();
        var inBoxSet = Guid.NewGuid();
        var standalone = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(boxSetA, "Collection A"));
            ctx.BaseItems.Add(CreateMovie(inBoxSet));
            ctx.BaseItems.Add(CreateMovie(standalone));
            AddManualLink(ctx, boxSetA, inBoxSet);
            ctx.SaveChanges();
        }

        var ids = _repository.GetItemList(CreateCollapseQuery()).Select(i => i.Id).ToHashSet();

        // The grouped movie is hidden behind its collection; the standalone movie stays visible.
        Assert.Equal(new HashSet<Guid> { boxSetA, standalone }, ids);
    }

    [Fact]
    public void GetItemList_BoxSetCollapse_NestedBoxSetRollsUpToRoot()
    {
        // Outer contains two movies plus the inner collection; inner contains two more movies.
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();
        var m1 = Guid.NewGuid();
        var m2 = Guid.NewGuid();
        var m3 = Guid.NewGuid();
        var m4 = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(outer, "Outer"));
            ctx.BaseItems.Add(CreateBoxSetEntity(inner, "Inner"));
            ctx.BaseItems.Add(CreateMovie(m1));
            ctx.BaseItems.Add(CreateMovie(m2));
            ctx.BaseItems.Add(CreateMovie(m3));
            ctx.BaseItems.Add(CreateMovie(m4));
            AddManualLink(ctx, outer, m1);
            AddManualLink(ctx, outer, m2);
            AddManualLink(ctx, outer, inner);
            AddManualLink(ctx, inner, m3);
            AddManualLink(ctx, inner, m4);
            ctx.SaveChanges();
        }

        var ids = _repository.GetItemList(CreateCollapseQuery()).Select(i => i.Id).ToHashSet();

        // Only the outermost collection surfaces; the nested collection and all movies are hidden.
        Assert.Equal(new HashSet<Guid> { outer }, ids);
    }

    [Fact]
    public void GetItemList_BoxSetCollapse_PureNestingSurfacesOuterNotInner()
    {
        // Outer contains only the inner collection, which holds the movies. The outer collection
        // has no direct movie of its own, yet it must still be the one that surfaces.
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();
        var m1 = Guid.NewGuid();
        var m2 = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(outer, "Outer"));
            ctx.BaseItems.Add(CreateBoxSetEntity(inner, "Inner"));
            ctx.BaseItems.Add(CreateMovie(m1));
            ctx.BaseItems.Add(CreateMovie(m2));
            AddManualLink(ctx, outer, inner);
            AddManualLink(ctx, inner, m1);
            AddManualLink(ctx, inner, m2);
            ctx.SaveChanges();
        }

        var ids = _repository.GetItemList(CreateCollapseQuery()).Select(i => i.Id).ToHashSet();

        Assert.Equal(new HashSet<Guid> { outer }, ids);
    }

    [Fact]
    public void GetItemList_BoxSetCollapse_TypeRestricted_NestedBoxSetRollsUpToRoot()
    {
        // Same nesting, but only Movies are collapsible (the per-type collapse path).
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();
        var m1 = Guid.NewGuid();
        var m2 = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(outer, "Outer"));
            ctx.BaseItems.Add(CreateBoxSetEntity(inner, "Inner"));
            ctx.BaseItems.Add(CreateMovie(m1));
            ctx.BaseItems.Add(CreateMovie(m2));
            AddManualLink(ctx, outer, inner);
            AddManualLink(ctx, inner, m1);
            AddManualLink(ctx, inner, m2);
            ctx.SaveChanges();
        }

        var query = CreateCollapseQuery(collapseTypes: [BaseItemKind.Movie]);
        var ids = _repository.GetItemList(query).Select(i => i.Id).ToHashSet();

        Assert.Equal(new HashSet<Guid> { outer }, ids);
    }

    [Fact]
    public void GetItemList_CollectionsLibrary_ShowsAllBoxSetsWithoutRollUp()
    {
        // Querying the collections library itself (BoxSet is the requested type) must never roll
        // up: both the outer and the nested collection stay visible.
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();
        var m1 = Guid.NewGuid();
        var m2 = Guid.NewGuid();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreateBoxSetEntity(outer, "Outer"));
            ctx.BaseItems.Add(CreateBoxSetEntity(inner, "Inner"));
            ctx.BaseItems.Add(CreateMovie(m1));
            ctx.BaseItems.Add(CreateMovie(m2));
            AddManualLink(ctx, outer, inner);
            AddManualLink(ctx, inner, m1);
            AddManualLink(ctx, inner, m2);
            ctx.SaveChanges();
        }

        var query = CreateCollapseQuery(includeTypes: [BaseItemKind.BoxSet]);
        var ids = _repository.GetItemList(query).Select(i => i.Id).ToHashSet();

        Assert.Equal(new HashSet<Guid> { outer, inner }, ids);
    }

    private InternalItemsQuery CreateCollapseQuery(BaseItemKind[]? collapseTypes = null, BaseItemKind[]? includeTypes = null)
    {
        return new InternalItemsQuery(new Database.Implementations.Entities.User("test", "auth", "reset"))
        {
            IncludeItemTypes = includeTypes ?? [BaseItemKind.Movie],
            CollapseBoxSetItems = true,
            CollapseBoxSetItemTypes = collapseTypes ?? [],
            // Isolate the BoxSet collapse from the alternate-version presentation grouping.
            GroupByPresentationUniqueKey = false
        };
    }

    private BaseItemEntity CreateMovie(Guid id)
    {
        return CreateMovieEntity(id, "Movie " + id.ToString("N"), id.ToString("N"), null);
    }

    private BaseItemEntity CreateBoxSetEntity(Guid id, string name)
    {
        return new BaseItemEntity
        {
            Id = id,
            Type = _boxSetTypeName,
            Name = name,
            PresentationUniqueKey = id.ToString("N"),
            MediaType = "Unknown",
            IsFolder = true,
            IsVirtualItem = false
        };
    }

    private static void AddManualLink(JellyfinDbContext context, Guid parentId, Guid childId)
    {
        // (ParentId, SortOrder) is the primary key, so every link of a parent needs its own order.
        var sortOrder = context.LinkedChildren.Local.Count(l => l.ParentId.Equals(parentId));

        context.LinkedChildren.Add(new LinkedChildEntity
        {
            ParentId = parentId,
            ChildId = childId,
            SortOrder = sortOrder,
            ChildType = Database.Implementations.Entities.LinkedChildType.Manual
        });
    }

    [Fact]
    public void GetItemList_LibraryWithoutThePrimaryOfTheGroup_KeepsTheVersionVisible()
    {
        var primaryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var versionId = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var sameLibraryPrimaryId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var sameLibraryVersionId = Guid.Parse("66666666-6666-6666-6666-666666666666");

        SeedCrossLibraryGroup(primaryId, versionId, sameLibraryPrimaryId, sameLibraryVersionId);

        var result = _repository.GetItemList(CreateLibraryQuery(_movieLibraryId));

        // The version stands in for the group in the library it lives in, because its primary is in
        // a library of its own; a group merged inside this library still collapses onto its primary.
        Assert.Contains(result, i => i.Id.Equals(versionId));
        Assert.Contains(result, i => i.Id.Equals(sameLibraryPrimaryId));
        Assert.DoesNotContain(result, i => i.Id.Equals(sameLibraryVersionId));
        Assert.DoesNotContain(result, i => i.Id.Equals(primaryId));
    }

    [Fact]
    public void GetItemList_LibraryHoldingThePrimary_ReturnsThePrimary()
    {
        var primaryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var versionId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        SeedCrossLibraryGroup(primaryId, versionId);

        var result = _repository.GetItemList(CreateLibraryQuery(_movie4KLibraryId));

        var item = Assert.Single(result);
        Assert.Equal(primaryId, item.Id);
    }

    [Fact]
    public void GetItemList_BothLibrariesOfACrossLibraryGroup_ReturnsItOnce()
    {
        var primaryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var versionId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        SeedCrossLibraryGroup(primaryId, versionId);

        var result = _repository.GetItemList(CreateLibraryQuery(_movieLibraryId, _movie4KLibraryId));

        // With both libraries in scope the presentation key grouping collapses the version.
        var item = Assert.Single(result);
        Assert.Equal(primaryId, item.Id);
    }

    [Fact]
    public void GetItems_LibraryWithoutThePrimaryOfTheGroup_CountsWhatItLists()
    {
        var primaryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var versionId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        SeedCrossLibraryGroup(primaryId, versionId);

        var listed = _repository.GetItemList(CreateLibraryQuery(_movieLibraryId)).Count;

        var query = CreateLibraryQuery(_movieLibraryId);
        query.EnableTotalRecordCount = true;
        query.Limit = 1;

        // The total the client pages against has to agree with the listing.
        Assert.Equal(1, listed);
        Assert.Equal(listed, _repository.GetItems(query).TotalRecordCount);
    }

    private static InternalItemsQuery CreateLibraryQuery(params Guid[] topParentIds)
    {
        return new InternalItemsQuery(new Database.Implementations.Entities.User("test", "auth", "reset"))
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            TopParentIds = topParentIds
        };
    }

    private void SeedCrossLibraryGroup(
        Guid primaryId,
        Guid versionId,
        Guid? sameLibraryPrimaryId = null,
        Guid? sameLibraryVersionId = null)
    {
        using var ctx = CreateDbContext();
        ctx.BaseItems.Add(CreateFolderEntity(_movieLibraryId, "Movies"));
        ctx.BaseItems.Add(CreateFolderEntity(_movie4KLibraryId, "Movies-4K"));

        // The 4K version heads the group and lives in a library of its own.
        ctx.BaseItems.Add(CreateMovieEntity(primaryId, "Movie - 4K", primaryId.ToString("N"), null, _movie4KLibraryId));
        ctx.BaseItems.Add(CreateMovieEntity(versionId, "Movie", primaryId.ToString("N"), primaryId, _movieLibraryId));

        if (sameLibraryPrimaryId.HasValue && sameLibraryVersionId.HasValue)
        {
            ctx.BaseItems.Add(CreateMovieEntity(sameLibraryPrimaryId.Value, "Other - 4K", sameLibraryPrimaryId.Value.ToString("N"), null, _movieLibraryId));
            ctx.BaseItems.Add(CreateMovieEntity(sameLibraryVersionId.Value, "Other", sameLibraryPrimaryId.Value.ToString("N"), sameLibraryPrimaryId.Value, _movieLibraryId));
        }

        ctx.SaveChanges();
    }

    private BaseItemEntity CreateFolderEntity(Guid id, string name)
    {
        return new BaseItemEntity
        {
            Id = id,
            Type = _folderTypeName,
            Name = name,
            Path = "/" + name,
            IsFolder = true
        };
    }

    private static InternalItemsQuery CreateQuery()
    {
        // IncludeOwnedItems keeps the alternate version rows in the query so the
        // grouping collapse is what picks the group representative.
        return new InternalItemsQuery(new Database.Implementations.Entities.User("test", "auth", "reset"))
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            IncludeOwnedItems = true
        };
    }

    private BaseItemEntity CreateMovieEntity(Guid id, string name, string presentationKey, Guid? primaryVersionId, Guid? libraryId = null)
    {
        return new BaseItemEntity
        {
            Id = id,
            Type = _movieTypeName,
            Name = name,
            ParentId = libraryId,
            TopParentId = libraryId,
            PresentationUniqueKey = presentationKey,
            PrimaryVersionId = primaryVersionId,
            MediaType = "Video",
            IsMovie = true,
            IsFolder = false,
            IsVirtualItem = false
        };
    }

    public sealed class Sqlite() : BaseItemRepositoryGroupingTests(new SqliteTestDatabase());
}
