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
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using ServerLibraryManager = Emby.Server.Implementations.Library.LibraryManager;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers which artist a music credit is linked to when it reaches <see cref="ServerLibraryManager.UpdatePeople"/>.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class ArtistCreditResolutionTests : SqliteDbTestFixture
{
    private const string FirstBand = "5b11f4ce-a62d-471e-81fc-a69a8278c7da";
    private const string SecondBand = "f2fb0ff0-5679-42ec-a55c-15109ce6e320";

    private static readonly Guid _trackId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _libraryId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid _folderArtistId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly ItemTypeLookup _lookup = new();
    private readonly IServerConfigurationManager? _previousConfigurationManager = BaseItem.ConfigurationManager;
    private readonly IFileSystem? _previousFileSystem = BaseItem.FileSystem;
    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager = BaseItem.MediaSourceManager;
    private readonly string _metadataPath = Path.Combine(Path.GetTempPath(), "jellyfin-artist-credit-" + Guid.NewGuid().ToString("N"));
    private readonly ServerLibraryManager _libraryManager;

    public ArtistCreditResolutionTests()
    {
        // The by-name paths and the save resolve through these process-wide statics; restored in Dispose.
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetValidFilename(It.IsAny<string>())).Returns<string>(name => name);
        BaseItem.FileSystem = fileSystem.Object;
        var configuration = new Mock<IServerConfigurationManager>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.PeoplePath).Returns(Path.Combine(_metadataPath, "People"));
        configuration.Setup(c => c.ApplicationPaths.ArtistsPath).Returns(Path.Combine(_metadataPath, "artists"));
        BaseItem.ConfigurationManager = configuration.Object;
        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(new BaseItemEntity { Id = _trackId, Type = _lookup.BaseItemKindNames[BaseItemKind.Audio], Name = "Track" });
            ctx.BaseItems.Add(new BaseItemEntity { Id = _libraryId, Type = _lookup.BaseItemKindNames[BaseItemKind.Folder], Name = "Music", IsFolder = true });
            ctx.SaveChanges();
        }

        AddArtist(_folderArtistId, "Nirvana", FirstBand, _libraryId);

        _libraryManager = CreateLibraryManager();
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetCollectionFolders(It.IsAny<BaseItem>())).Returns(new List<Folder>());
        libraryManager.Setup(l => l.GetItemById(It.IsAny<Guid>())).Returns<Guid>(id => _libraryManager.GetItemById(id));
        BaseItem.LibraryManager = libraryManager.Object;
    }

    protected override void Dispose(bool disposing)
    {
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        BaseItem.FileSystem = _previousFileSystem!;
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.MediaSourceManager = _previousMediaSourceManager!;
        if (Directory.Exists(_metadataPath))
        {
            Directory.Delete(_metadataPath, true);
        }

        base.Dispose(disposing);
    }

    [Theory]
    [InlineData(PersonKind.Artist, MetadataProvider.MusicBrainzArtist)]
    [InlineData(PersonKind.AlbumArtist, MetadataProvider.MusicBrainzAlbumArtist)]
    public void UpdatePeople_CreditWithAnotherBandsId_GetsItsOwnArtist(PersonKind kind, MetadataProvider provider)
    {
        _libraryManager.UpdatePeople(Track(kind, "Nirvana"), [Credit("Nirvana", kind, provider, SecondBand)]);

        var artistId = GetLinkedItemId(kind);
        Assert.NotEqual(_folderArtistId, artistId);
        Assert.Equal([("MusicBrainzArtist", SecondBand)], GetProviderIds(artistId));
        Assert.Equal([("MusicBrainzArtist", FirstBand)], GetProviderIds(_folderArtistId));
    }

    [Fact]
    public void UpdatePeople_NamesakeWithoutIdsBesideTheFolderArtist_LeavesTheFolderArtistsIdAlone()
    {
        var namesakeId = Guid.NewGuid();
        AddArtist(namesakeId, "Nirvana", null);

        _libraryManager.UpdatePeople(
            Track(PersonKind.Artist, "Nirvana"),
            [Credit("Nirvana", PersonKind.Artist, MetadataProvider.MusicBrainzArtist, SecondBand)]);

        Assert.Equal(namesakeId, GetLinkedItemId(PersonKind.Artist));
        Assert.Equal([("MusicBrainzArtist", FirstBand)], GetProviderIds(_folderArtistId));
    }

    [Fact]
    public void UpdatePeople_ArtistAndAlbumArtistOfOneBand_ShareOneArtist()
    {
        var track = new Audio { Id = _trackId, Artists = ["New Band"], AlbumArtists = ["New Band"] };

        _libraryManager.UpdatePeople(
            track,
            [
                Credit("New Band", PersonKind.AlbumArtist, MetadataProvider.MusicBrainzAlbumArtist, SecondBand),
                Credit("New Band", PersonKind.Artist, MetadataProvider.MusicBrainzArtist, SecondBand)
            ]);

        Assert.Equal(GetLinkedItemId(PersonKind.AlbumArtist), GetLinkedItemId(PersonKind.Artist));
    }

    [Fact]
    public void UpdatePeople_TrackInTheArtistsFolder_CorrectsAnIdThatWasOnlySearchedFor()
    {
        var track = Track(PersonKind.Artist, "Nirvana");
        track.ParentId = _folderArtistId;

        _libraryManager.UpdatePeople(track, [Credit("Nirvana", PersonKind.Artist, MetadataProvider.MusicBrainzArtist, SecondBand)]);

        Assert.Equal(_folderArtistId, GetLinkedItemId(PersonKind.Artist));
        Assert.Equal([("MusicBrainzArtist", SecondBand)], GetProviderIds(_folderArtistId));
    }

    [Fact]
    public void UpdatePeople_TrackInALockedArtistsFolder_KeepsTheLockedId()
    {
        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Single(e => e.Id.Equals(_folderArtistId)).IsLocked = true;
            ctx.SaveChanges();
        }

        var track = Track(PersonKind.Artist, "Nirvana");
        track.ParentId = _folderArtistId;

        _libraryManager.UpdatePeople(track, [Credit("Nirvana", PersonKind.Artist, MetadataProvider.MusicBrainzArtist, SecondBand)]);

        Assert.Equal(_folderArtistId, GetLinkedItemId(PersonKind.Artist));
        Assert.Equal([("MusicBrainzArtist", FirstBand)], GetProviderIds(_folderArtistId));
    }

    [Theory]
    [InlineData(PersonKind.Artist)]
    [InlineData(PersonKind.AlbumArtist)]
    public void UpdatePeople_ArtistWasRenamed_KeepsItsLink(PersonKind kind)
    {
        // An album lists its artists by name only, so a refresh hands over a credit without any id.
        _libraryManager.UpdatePeople(Track(kind, "Nirvana"), [new PersonInfo { Name = "Nirvana", Type = kind }]);
        Assert.Equal(_folderArtistId, GetLinkedItemId(kind));

        using (var ctx = CreateDbContext())
        {
            var artist = ctx.BaseItems.Single(e => e.Id.Equals(_folderArtistId));
            artist.Name = "Nirvana (US)";
            artist.CleanName = artist.Name.GetCleanValue();
            ctx.SaveChanges();
        }

        _libraryManager.UpdatePeople(Track(kind, "Nirvana"), [new PersonInfo { Name = "Nirvana", Type = kind }]);

        Assert.Equal(_folderArtistId, GetLinkedItemId(kind));
    }

    [Fact]
    public void UpdatePeople_ArtistLeftTheList_DropsItsCredit()
    {
        // A refresh no provider returned a cast for hands back the stored credits.
        var video = new MusicVideo { Id = _trackId, Artists = ["Nirvana"] };
        _libraryManager.UpdatePeople(video, []);
        Assert.Equal(_folderArtistId, GetLinkedItemId(PersonKind.Artist));

        video.Artists = ["Somebody New"];
        _libraryManager.UpdatePeople(video, [new PersonInfo { Name = "Nirvana", Type = PersonKind.Artist, PersonItemId = _folderArtistId }]);

        using var ctx = CreateDbContext();
        Assert.Equal(["Somebody New"], ctx.PeopleBaseItemMap.Select(m => m.People.Name).ToArray());
    }

    [Fact]
    public void UpdatePeople_ArtistListWithoutPeople_CreditsAnArtistAndNoPerson()
    {
        _libraryManager.UpdatePeople(Track(PersonKind.Artist, "Miles Davis"), []);

        Assert.Equal(_lookup.BaseItemKindNames[BaseItemKind.MusicArtist], GetItemType(GetLinkedItemId(PersonKind.Artist)));
        using var ctx = CreateDbContext();
        Assert.Empty(ctx.BaseItems.Where(e => e.Type == _lookup.BaseItemKindNames[BaseItemKind.Person]));
    }

    [Fact]
    public void UpdatePeople_ComposerSharingTheArtistsName_IsLinkedToAPerson()
    {
        _libraryManager.UpdatePeople(
            Track(PersonKind.Artist, "Miles Davis"),
            [new PersonInfo { Name = "Miles Davis", Type = PersonKind.Composer }]);

        Assert.Equal(_lookup.BaseItemKindNames[BaseItemKind.MusicArtist], GetItemType(GetLinkedItemId(PersonKind.Artist)));
        Assert.Equal(_lookup.BaseItemKindNames[BaseItemKind.Person], GetItemType(GetLinkedItemId(PersonKind.Composer)));
    }

    [Fact]
    public void UpdatePeople_ArtistCreditCarryingAPersonsId_IsLinkedToTheArtist()
    {
        var person = _libraryManager.GetOrCreatePerson("Nirvana")!;

        _libraryManager.UpdatePeople(
            Track(PersonKind.Artist, "Nirvana"),
            [new PersonInfo { Name = "Nirvana", Type = PersonKind.Artist, PersonItemId = person.Id }]);

        Assert.Equal(_folderArtistId, GetLinkedItemId(PersonKind.Artist));
    }

    private static Audio Track(PersonKind kind, string artist)
        => kind == PersonKind.AlbumArtist
            ? new Audio { Id = _trackId, AlbumArtists = [artist] }
            : new Audio { Id = _trackId, Artists = [artist] };

    private static PersonInfo Credit(string name, PersonKind kind, MetadataProvider provider, string id)
    {
        var credit = new PersonInfo { Name = name, Type = kind };
        credit.ProviderIds[provider.ToString()] = id;
        return credit;
    }

    private void AddArtist(Guid id, string name, string? musicBrainzId, Guid? parentId = null)
    {
        using var ctx = CreateDbContext();
        ctx.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = _lookup.BaseItemKindNames[BaseItemKind.MusicArtist],
            Name = name,
            CleanName = name.GetCleanValue(),
            DateCreated = DateTime.UtcNow,
            ParentId = parentId,
            IsFolder = parentId is not null
        });
        if (musicBrainzId is not null)
        {
            ctx.BaseItemProviders.Add(new BaseItemProvider { Item = null!, ItemId = id, ProviderId = "MusicBrainzArtist", ProviderValue = musicBrainzId });
        }

        ctx.SaveChanges();
    }

    private Guid GetLinkedItemId(PersonKind kind)
    {
        var personType = kind.ToString();
        using var ctx = CreateDbContext();
        return ctx.PeopleBaseItemMap
            .Where(m => m.ItemId.Equals(_trackId) && m.People.PersonType == personType)
            .Select(m => m.People.ItemId)
            .Single();
    }

    private string GetItemType(Guid id)
    {
        using var ctx = CreateDbContext();
        return ctx.BaseItems.Single(e => e.Id.Equals(id)).Type;
    }

    private (string Provider, string Value)[] GetProviderIds(Guid id)
    {
        using var ctx = CreateDbContext();
        return ctx.BaseItemProviders
            .Where(e => e.ItemId.Equals(id))
            .Select(e => new { e.ProviderId, e.ProviderValue })
            .AsEnumerable()
            .Select(e => (e.ProviderId, e.ProviderValue))
            .ToArray();
    }

    private ServerLibraryManager CreateLibraryManager()
    {
        var repository = CreateBaseItemRepository(_lookup);
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(h => h.ReverseVirtualPath(It.IsAny<string>())).Returns<string>(path => path);
        fixture.Inject<IItemRepository>(repository);
        fixture.Inject<IItemPersistenceService>(new ItemPersistenceService(
            CreateDbContextFactory(),
            appHost.Object,
            NullLogger<ItemPersistenceService>.Instance));
        fixture.Inject<IPeopleRepository>(new PeopleRepository(CreateDbContextFactory(), _lookup, new Mock<IItemQueryHelpers>().Object));
        fixture.Inject<ILinkedChildrenService>(new LinkedChildrenService(CreateDbContextFactory(), _lookup, repository));
        return fixture.Create<ServerLibraryManager>();
    }
}
