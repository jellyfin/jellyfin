using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;
using ServerLibraryManager = Emby.Server.Implementations.Library.LibraryManager;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers which person a credit is linked to when it reaches <see cref="ServerLibraryManager.UpdatePeople"/>
/// without the provider ids that linked it, as the metadata editor and an NFO hand it in.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class PersonCreditResolutionTests : SqliteDbTestFixture
{
    private static readonly Guid _movieId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _linkedPersonId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid _otherPersonId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private readonly IServerConfigurationManager? _previousConfigurationManager;
    private readonly IFileSystem? _previousFileSystem;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager;
    private readonly string _peoplePath;
    private readonly ServerLibraryManager _libraryManager;

    public PersonCreditResolutionTests()
    {
        // Person.GetPath resolves through these process-wide statics; restored in Dispose.
        _previousConfigurationManager = BaseItem.ConfigurationManager;
        _previousFileSystem = BaseItem.FileSystem;
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousMediaSourceManager = BaseItem.MediaSourceManager;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetValidFilename(It.IsAny<string>())).Returns<string>(name => name);
        BaseItem.FileSystem = fileSystem.Object;
        _peoplePath = Path.Combine(Path.GetTempPath(), "jellyfin-person-credit-" + Guid.NewGuid().ToString("N"));
        var configuration = new Mock<IServerConfigurationManager>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.PeoplePath).Returns(_peoplePath);
        BaseItem.ConfigurationManager = configuration.Object;

        var lookup = new ItemTypeLookup();
        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(
                new BaseItemEntity
                {
                    Id = _movieId,
                    Type = lookup.BaseItemKindNames[BaseItemKind.Movie],
                    Name = "Movie",
                    CleanName = "movie",
                    MediaType = "Video",
                    IsMovie = true
                },
                CreatePersonEntity(lookup, _linkedPersonId, "John Smith"),
                CreatePersonEntity(lookup, _otherPersonId, "Someone Else"));
            ctx.BaseItemProviders.Add(new BaseItemProvider
            {
                Item = null!,
                ItemId = _linkedPersonId,
                ProviderId = "Tmdb",
                ProviderValue = "1"
            });

            // Linked by its Tmdb id to a person who carries a different spelling.
            var creditId = Guid.NewGuid();
            ctx.Peoples.Add(new People
            {
                Id = creditId,
                Name = "Jonathan Smith",
                CleanName = "Jonathan Smith".GetCleanValue(),
                ItemId = _linkedPersonId,
                PersonType = nameof(PersonKind.Actor)
            });
            ctx.PeopleBaseItemMap.Add(new PeopleBaseItemMap
            {
                Item = null!,
                ItemId = _movieId,
                People = null!,
                PeopleId = creditId,
                ListOrder = 0,
                Role = "Hero"
            });
            ctx.SaveChanges();
        }

        _libraryManager = CreateLibraryManager(lookup);

        // Saving a person asks for the libraries it belongs to, which is none.
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetCollectionFolders(It.IsAny<BaseItem>())).Returns(new List<Folder>());
        BaseItem.LibraryManager = libraryManager.Object;
    }

    protected override void Dispose(bool disposing)
    {
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        BaseItem.FileSystem = _previousFileSystem!;
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.MediaSourceManager = _previousMediaSourceManager!;
        if (Directory.Exists(_peoplePath))
        {
            Directory.Delete(_peoplePath, true);
        }

        base.Dispose(disposing);
    }

    [Fact]
    public void UpdatePeople_CreditWithoutIds_KeepsTheItemsExistingLink()
    {
        // What an NFO the saver wrote hands back: name, role and type, no provider ids.
        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("Jonathan Smith")]);

        Assert.Equal(_linkedPersonId, GetLinkedPersonId());
    }

    [Fact]
    public void UpdatePeople_EditorSaveCarryingThePersonId_KeepsTheLink()
    {
        var credit = Credit("Jonathan Smith");
        credit.PersonItemId = _linkedPersonId;

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [credit]);

        Assert.Equal(_linkedPersonId, GetLinkedPersonId());
    }

    [Fact]
    public void UpdatePeople_EditorRenamedTheCastEntry_DropsTheStalePersonId()
    {
        // The editor keeps the row's id when its name is changed to somebody else.
        var credit = Credit("Someone Else");
        credit.PersonItemId = _linkedPersonId;

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [credit]);

        Assert.Equal(_otherPersonId, GetLinkedPersonId());
    }

    [Fact]
    public void UpdatePeople_CreditWithProviderId_ResolvesThroughIt()
    {
        var credit = Credit("Jonathan Smith");
        credit.ProviderIds["Tmdb"] = "1";

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [credit]);

        Assert.Equal(_linkedPersonId, GetLinkedPersonId());
    }

    [Fact]
    public void UpdatePeople_PersonSharingAnArtistsName_IsNotLinkedToTheArtist()
    {
        var artistId = Guid.NewGuid();
        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(new BaseItemEntity
            {
                Id = artistId,
                Type = new ItemTypeLookup().BaseItemKindNames[BaseItemKind.MusicArtist],
                Name = "Someone Else",
                CleanName = "Someone Else".GetCleanValue(),
                IsFolder = true
            });
            var creditId = Guid.NewGuid();
            ctx.Peoples.Add(new People
            {
                Id = creditId,
                Name = "Someone Else",
                CleanName = "Someone Else".GetCleanValue(),
                ItemId = artistId,
                PersonType = nameof(PersonKind.Artist)
            });
            ctx.PeopleBaseItemMap.Add(new PeopleBaseItemMap { Item = null!, ItemId = _movieId, People = null!, PeopleId = creditId, Role = string.Empty });
            ctx.SaveChanges();
        }

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("Someone Else")]);

        Assert.Equal(_otherPersonId, GetLinkedPersonId());
    }

    [Fact]
    public void UpdatePeople_TwoPeopleOfOneNameWithoutIds_KeepsEachCreditOnItsPerson()
    {
        // What an NFO the saver wrote hands back for two humans of one name: only the roles differ.
        AddStoredCredit("Jonathan Smith", _otherPersonId, "Villain");

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("Jonathan Smith", "Villain"), Credit("Jonathan Smith")]);

        Assert.Equal(_linkedPersonId, GetLinkedPersonId("Hero"));
        Assert.Equal(_otherPersonId, GetLinkedPersonId("Villain"));
    }

    [Fact]
    public void UpdatePeople_TwoPeopleOfOneNameWithNewRoles_StayTwoPeople()
    {
        AddStoredCredit("Jonathan Smith", _otherPersonId, "Villain");

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("Jonathan Smith", "Held"), Credit("Jonathan Smith", "Schurke")]);

        Assert.Equal(_linkedPersonId, GetLinkedPersonId("Held"));
        Assert.Equal(_otherPersonId, GetLinkedPersonId("Schurke"));
    }

    [Fact]
    public void UpdatePeople_FirstRefreshWithTwoPeopleOfOneName_CreatesTwoPeople()
    {
        _libraryManager.UpdatePeople(
            new Movie { Id = _movieId },
            [Credit("Twin Name", "Hero", "10"), Credit("Twin Name", "Villain", "20")]);

        var hero = GetLinkedPersonId("Hero");
        var villain = GetLinkedPersonId("Villain");
        Assert.NotEqual(hero, villain);
        Assert.Equal("10", GetTmdbId(hero));
        Assert.Equal("20", GetTmdbId(villain));
    }

    [Fact]
    public void UpdatePeople_EveryPersonOfThatNameIsSomebodyElse_CreatesASuffixedPerson()
    {
        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("John Smith", "Hero", "2")]);

        var personId = GetLinkedPersonId();
        Assert.NotEqual(_linkedPersonId, personId);
        Assert.Equal("1", GetTmdbId(_linkedPersonId));
        Assert.Equal("2", GetTmdbId(personId));
        using var ctx = CreateDbContext();
        Assert.EndsWith("John Smith [Tmdb-2]", ctx.BaseItems.Single(e => e.Id.Equals(personId)).Path, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdatePeople_PersonOfThatNameWithoutConflictingIds_IsReused()
    {
        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("Someone Else", "Hero", "3")]);

        Assert.Equal(_otherPersonId, GetLinkedPersonId());
        Assert.Equal("3", GetTmdbId(_otherPersonId));
    }

    [Fact]
    public void UpdatePeople_NamesakeWithoutIdsBesideAConflictingPerson_LeavesTheConflictingPersonAlone()
    {
        // The older John Smith is somebody else, the newer one could be anybody.
        var namesakeId = Guid.NewGuid();
        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(CreatePersonEntity(new ItemTypeLookup(), namesakeId, "John Smith"));
            ctx.SaveChanges();
        }

        _libraryManager.UpdatePeople(new Movie { Id = _movieId }, [Credit("John Smith", "Hero", "2")]);

        Assert.Equal(namesakeId, GetLinkedPersonId());
        Assert.Equal("1", GetTmdbId(_linkedPersonId));
        Assert.Equal("2", GetTmdbId(namesakeId));
    }

    private static PersonInfo Credit(string name, string role = "Hero", string? tmdbId = null)
    {
        var credit = new PersonInfo
        {
            Name = name,
            Role = role,
            Type = PersonKind.Actor
        };
        if (tmdbId is not null)
        {
            credit.ProviderIds["Tmdb"] = tmdbId;
        }

        return credit;
    }

    private static BaseItemEntity CreatePersonEntity(ItemTypeLookup lookup, Guid id, string name) => new()
    {
        Id = id,
        Type = lookup.BaseItemKindNames[BaseItemKind.Person],
        Name = name,
        CleanName = name.GetCleanValue(),
        DateCreated = DateTime.UtcNow
    };

    private void AddStoredCredit(string name, Guid personId, string role)
    {
        using var ctx = CreateDbContext();
        var creditId = Guid.NewGuid();
        ctx.Peoples.Add(new People
        {
            Id = creditId,
            Name = name,
            CleanName = name.GetCleanValue(),
            ItemId = personId,
            PersonType = nameof(PersonKind.Actor)
        });
        ctx.PeopleBaseItemMap.Add(new PeopleBaseItemMap
        {
            Item = null!,
            ItemId = _movieId,
            People = null!,
            PeopleId = creditId,
            ListOrder = 1,
            Role = role
        });
        ctx.SaveChanges();
    }

    private string? GetTmdbId(Guid personId)
    {
        using var ctx = CreateDbContext();
        return ctx.BaseItemProviders
            .Where(e => e.ItemId.Equals(personId) && e.ProviderId == "Tmdb")
            .Select(e => e.ProviderValue)
            .SingleOrDefault();
    }

    private Guid GetLinkedPersonId(string role)
    {
        using var ctx = CreateDbContext();
        return ctx.PeopleBaseItemMap
            .Where(e => e.ItemId.Equals(_movieId) && e.Role == role)
            .Select(e => e.People.ItemId)
            .Single();
    }

    private Guid GetLinkedPersonId()
    {
        using var ctx = CreateDbContext();
        return ctx.PeopleBaseItemMap
            .Include(e => e.People)
            .Where(e => e.ItemId.Equals(_movieId))
            .Select(e => e.People.ItemId)
            .Single();
    }

    private ServerLibraryManager CreateLibraryManager(ItemTypeLookup lookup)
    {
        var repository = CreateBaseItemRepository(lookup);
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        fixture.Inject<IItemRepository>(repository);
        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(h => h.ReverseVirtualPath(It.IsAny<string>())).Returns<string>(path => path);
        fixture.Inject<IItemPersistenceService>(new ItemPersistenceService(
            CreateDbContextFactory(),
            appHost.Object,
            NullLogger<ItemPersistenceService>.Instance));
        fixture.Inject<IPeopleRepository>(new PeopleRepository(CreateDbContextFactory(), lookup, new Mock<IItemQueryHelpers>().Object));
        fixture.Inject<ILinkedChildrenService>(new LinkedChildrenService(CreateDbContextFactory(), lookup, repository));
        return fixture.Create<ServerLibraryManager>();
    }
}
