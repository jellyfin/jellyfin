using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Music;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Music;

[Collection("LibraryManagerTests")]
public sealed class AlbumMetadataServiceTests : IDisposable
{
    private const string TrackReleaseId = "11111111-1111-1111-1111-111111111111";
    private const string NfoReleaseId = "22222222-2222-2222-2222-222222222222";
    private const string RemoteReleaseId = "33333333-3333-3333-3333-333333333333";
    private static readonly DateTime _existingStamp = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _trackPremiereDate = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _nfoPremiereDate = new(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly Mock<IProviderManager> _providerManager = new();

    public AlbumMetadataServiceTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;
        _libraryManager.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>()))
            .Returns(new LibraryOptions { SaveLocalMetadata = true });
        _libraryManager.Setup(l => l.ReattachUserDataAsync(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        BaseItem.LibraryManager = _libraryManager.Object;

        _providerManager.Setup(p => p.GetImageProviders(It.IsAny<BaseItem>(), It.IsAny<ImageRefreshOptions>()))
            .Returns(Array.Empty<IImageProvider>());
        _providerManager.Setup(p => p.GetMetadataSavers(It.IsAny<BaseItem>(), It.IsAny<LibraryOptions>()))
            .Returns([Mock.Of<IMetadataSaver>()]);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshMetadata_FirstImport_PrefersLocalNfoOverTracksAndRemote(bool fullNfo)
    {
        var album = CreateAlbum(firstRefresh: true);
        var local = new MusicAlbum { Name = "Test Album Title" };
        if (fullNfo)
        {
            local.Genres = ["NFO Genre"];
            local.ProductionYear = 2010;
            local.PremiereDate = _nfoPremiereDate;
            local.Overview = "NFO overview";
            local.SetProviderId(MetadataProvider.MusicBrainzAlbum, NfoReleaseId);
        }

        var remote = new MusicAlbum
        {
            Name = "Remote Album",
            Genres = ["Remote Genre"],
            ProductionYear = 2020,
            PremiereDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Overview = "Remote overview"
        };
        remote.SetProviderId(MetadataProvider.MusicBrainzAlbum, RemoteReleaseId);

        await RefreshAsync(album, LocalProvider(local), RemoteProvider(remote)).ConfigureAwait(true);

        Assert.Equal(2, album.SaveCount);
        Assert.Equal("Test Album Title", album.SavedName);
        Assert.Equal("Test Album Title", album.Name);
        Assert.Equal(["Track Artist"], album.Artists);
        Assert.Equal(["Track Album Artist"], album.AlbumArtists);
        Assert.Equal(fullNfo ? "NFO Genre" : "Track Genre", Assert.Single(album.Genres));
        Assert.Equal(fullNfo ? 2010 : 2000, album.ProductionYear);
        Assert.Equal(fullNfo ? _nfoPremiereDate : _trackPremiereDate, album.PremiereDate);
        Assert.Equal(fullNfo ? NfoReleaseId : TrackReleaseId, album.GetProviderId(MetadataProvider.MusicBrainzAlbum));
        Assert.Equal(fullNfo ? "NFO overview" : "Remote overview", album.Overview);
        Assert.Equal("en", album.PreferredMetadataLanguage);
        Assert.Equal("US", album.PreferredMetadataCountryCode);
        Assert.Equal(_existingStamp, album.DateModified);
        Assert.True(album.SavedUpdateType.HasFlag(ItemUpdateType.MetadataEdit));
        _libraryManager.Verify(l => l.ReattachUserDataAsync(album, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RefreshMetadata_FirstImportWithoutLocalNfo_KeepsTrackTagsOverRemote()
    {
        var album = CreateAlbum(firstRefresh: true);
        var remote = new MusicAlbum
        {
            Name = "Remote Album",
            Genres = ["Remote Genre"],
            ProductionYear = 2020,
            PremiereDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Overview = "Remote overview"
        };
        remote.SetProviderId(MetadataProvider.MusicBrainzAlbum, RemoteReleaseId);

        await RefreshAsync(album, LocalProvider(null), RemoteProvider(remote)).ConfigureAwait(true);

        Assert.Equal(2, album.SaveCount);
        Assert.Equal("Original Tag", album.SavedName);
        Assert.Equal("Original Tag", album.Name);
        Assert.Equal(["Track Artist"], album.Artists);
        Assert.Equal(["Track Album Artist"], album.AlbumArtists);
        Assert.Equal(["Track Genre"], album.Genres);
        Assert.Equal(2000, album.ProductionYear);
        Assert.Equal(_trackPremiereDate, album.PremiereDate);
        Assert.Equal(TrackReleaseId, album.GetProviderId(MetadataProvider.MusicBrainzAlbum));
        Assert.Equal("Remote overview", album.Overview);
    }

    [Fact]
    public async Task RefreshMetadata_ExistingAlbumFullRefreshWithChildChange_DoesNotOverwriteManualOverviewWithStaleNfo()
    {
        var album = CreateAlbum(firstRefresh: false);
        album.Overview = "Manual database overview";
        var staleNfo = new MusicAlbum
        {
            Name = "Stale NFO Title",
            Overview = "Stale NFO overview"
        };
        var remote = new MusicAlbum
        {
            Name = "Remote Album",
            Overview = "Remote overview"
        };

        await RefreshAsync(album, LocalProvider(staleNfo), RemoteProvider(remote)).ConfigureAwait(true);

        Assert.Equal(1, album.SaveCount);
        Assert.Equal("Manual database overview", album.Overview);
        Assert.Equal("Existing tagline", album.Tagline);
        Assert.Equal("en", album.PreferredMetadataLanguage);
        Assert.Equal("US", album.PreferredMetadataCountryCode);
        Assert.Equal(_existingStamp, album.DateModified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshMetadata_ExistingAlbumWithoutLocalNfo_UsesChangedTrackMetadata(bool hasRemote)
    {
        var album = CreateAlbum(firstRefresh: false);
        var local = LocalProvider(null);

        if (hasRemote)
        {
            await RefreshAsync(album, local, RemoteProvider(new MusicAlbum
            {
                Name = "Remote album",
                Genres = ["Remote genre"],
                ProductionYear = 2020,
                Overview = "Remote overview"
            })).ConfigureAwait(true);
        }
        else
        {
            await RefreshAsync(album, local).ConfigureAwait(true);
        }

        Assert.Equal(1, album.SaveCount);
        Assert.Equal("Original Tag", album.SavedName);
        Assert.Equal("Original Tag", album.Name);
        Assert.Equal(["Track Artist"], album.Artists);
        Assert.Equal(["Track Album Artist"], album.AlbumArtists);
        Assert.Equal(["Track Genre"], album.Genres);
        Assert.Equal(2000, album.ProductionYear);
        Assert.Equal(hasRemote ? "Remote overview" : null, album.Overview);
        Assert.True(album.SavedUpdateType.HasFlag(ItemUpdateType.MetadataEdit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshMetadata_LockedName_PreservesName(bool firstRefresh)
    {
        var album = CreateAlbum(firstRefresh);
        album.LockedFields = [MetadataField.Name];

        await RefreshAsync(album, LocalProvider(new MusicAlbum { Name = "Test Album Title" })).ConfigureAwait(true);

        Assert.Equal("Existing Album", album.SavedName);
        Assert.Equal("Existing Album", album.Name);
        Assert.Equal(["Track Artist"], album.Artists);
        Assert.True(album.SavedUpdateType.HasFlag(ItemUpdateType.MetadataEdit));
    }

    private static TestAlbum CreateAlbum(bool firstRefresh)
    {
        var track = new Audio
        {
            Id = Guid.NewGuid(),
            Name = "Track",
            Album = "Original Tag",
            Artists = ["Track Artist"],
            AlbumArtists = ["Track Album Artist"],
            Genres = ["Track Genre"],
            ProductionYear = 2000,
            PremiereDate = _trackPremiereDate,
            PreferredMetadataLanguage = "en",
            PreferredMetadataCountryCode = "US"
        };
        track.SetProviderId(MetadataProvider.MusicBrainzAlbum, TrackReleaseId);

        return new TestAlbum
        {
            Id = Guid.NewGuid(),
            Children = [track],
            Name = "Existing Album",
            Artists = ["Old Artist"],
            AlbumArtists = ["Old Album Artist"],
            Tagline = "Existing tagline",
            PreferredMetadataLanguage = "en",
            PreferredMetadataCountryCode = "US",
            DateLastRefreshed = firstRefresh ? DateTime.MinValue : _existingStamp,
            DateModified = _existingStamp
        };
    }

    private static ILocalMetadataProvider<MusicAlbum> LocalProvider(MusicAlbum? local)
    {
        var provider = new Mock<ILocalMetadataProvider<MusicAlbum>>();
        provider.Setup(p => p.Name).Returns("Local NFO");
        provider.Setup(p => p.GetMetadata(It.IsAny<ItemInfo>(), It.IsAny<IDirectoryService>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(local is null
                ? new MetadataResult<MusicAlbum> { HasMetadata = false }
                : new MetadataResult<MusicAlbum> { HasMetadata = true, Item = local });
        return provider.Object;
    }

    private static IRemoteMetadataProvider<MusicAlbum, AlbumInfo> RemoteProvider(MusicAlbum remote)
    {
        var provider = new Mock<IRemoteMetadataProvider<MusicAlbum, AlbumInfo>>();
        provider.Setup(p => p.Name).Returns("Remote");
        provider.Setup(p => p.GetMetadata(It.IsAny<AlbumInfo>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MetadataResult<MusicAlbum> { HasMetadata = true, Item = remote });
        return provider.Object;
    }

    private async Task RefreshAsync(TestAlbum album, params IMetadataProvider<MusicAlbum>[] providers)
    {
        _providerManager.Setup(p => p.GetMetadataProviders<MusicAlbum>(It.IsAny<BaseItem>(), It.IsAny<LibraryOptions>()))
            .Returns(providers);
        var itemRepository = new Mock<IItemRepository>();
        itemRepository.Setup(r => r.ItemExistsAsync(It.IsAny<Guid>())).ReturnsAsync(true);
        var service = new AlbumMetadataService(
            Mock.Of<IServerConfigurationManager>(),
            NullLogger<AlbumMetadataService>.Instance,
            _providerManager.Object,
            Mock.Of<IFileSystem>(),
            _libraryManager.Object,
            Mock.Of<IExternalDataManager>(),
            itemRepository.Object);

        await service.RefreshMetadata(
            album,
            new MetadataRefreshOptions(Mock.Of<IDirectoryService>())
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllMetadata = false
            },
            CancellationToken.None).ConfigureAwait(true);
    }

    private sealed class TestAlbum : MusicAlbum
    {
        public int SaveCount { get; private set; }

        public string? SavedName { get; private set; }

        public ItemUpdateType SavedUpdateType { get; private set; }

        public override ItemUpdateType OnMetadataChanged() => ItemUpdateType.None;

        public override Task UpdateToRepositoryAsync(ItemUpdateType updateReason, CancellationToken cancellationToken)
        {
            SaveCount++;
            SavedName = Name;
            SavedUpdateType = updateReason;
            return Task.CompletedTask;
        }
    }
}
