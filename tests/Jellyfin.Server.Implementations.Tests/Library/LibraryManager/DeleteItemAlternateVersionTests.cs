using System;
using System.Collections.Generic;
using System.Threading;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Sorting;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library.LibraryManager;

public sealed class DeleteItemAlternateVersionTests : IDisposable
{
    private const string OldPrimaryPath = "/movies/Up/Up - 1080p.mkv";
    private const string SurvivingPrimaryPath = "/movies/Up/Up - 2160p.mkv";
    private const string AlternatePath = "/movies/Up/Up - 720p.mkv";

    private readonly Emby.Server.Implementations.Library.LibraryManager _libraryManager;
    private readonly Mock<IItemPersistenceService> _persistenceServiceMock;
    private readonly Mock<ILinkedChildrenService> _linkedChildrenServiceMock;
    private readonly Movie _oldPrimary;
    private readonly Movie _survivingPrimary;
    private readonly Movie _alternate;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager;
    private readonly IItemRepository? _previousItemRepository;

    public DeleteItemAlternateVersionTests()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        fixture.Freeze<Mock<IServerConfigurationManager>>()
            .Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        _persistenceServiceMock = fixture.Freeze<Mock<IItemPersistenceService>>();
        _linkedChildrenServiceMock = fixture.Freeze<Mock<ILinkedChildrenService>>();
        var itemRepositoryMock = fixture.Freeze<Mock<IItemRepository>>();

        var fileSystemMock = fixture.Freeze<Mock<IFileSystem>>();
        fileSystemMock
            .Setup(f => f.GetFileInfo(It.IsAny<string>()))
            .Returns<string>(path => new FileSystemMetadata { FullName = path });
        fileSystemMock
            .Setup(f => f.FileExists(It.IsAny<string>()))
            .Returns<string>(path => string.Equals(path, AlternatePath, StringComparison.Ordinal)
                || string.Equals(path, SurvivingPrimaryPath, StringComparison.Ordinal));

        _libraryManager = fixture.Build<Emby.Server.Implementations.Library.LibraryManager>()
            .Do(s => s.AddParts(
                fixture.Create<IEnumerable<IResolverIgnoreRule>>(),
                [],
                fixture.Create<IEnumerable<IIntroProvider>>(),
                fixture.Create<IEnumerable<IBaseItemComparer>>(),
                fixture.Create<IEnumerable<ILibraryPostScanTask>>()))
            .Create();

        // BaseItem resolves these through process-wide statics; restored in Dispose.
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousMediaSourceManager = BaseItem.MediaSourceManager;
        _previousItemRepository = BaseItem.ItemRepository;
        BaseItem.LibraryManager = _libraryManager;

        var mediaSourceManagerMock = new Mock<IMediaSourceManager>();
        mediaSourceManagerMock.Setup(m => m.GetMediaStreams(It.IsAny<Guid>())).Returns([]);
        mediaSourceManagerMock.Setup(m => m.GetMediaAttachments(It.IsAny<Guid>())).Returns([]);
        BaseItem.MediaSourceManager = mediaSourceManagerMock.Object;

        itemRepositoryMock.Setup(i => i.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([]);
        BaseItem.ItemRepository = itemRepositoryMock.Object;

        BaseItem.FileSystem ??= fixture.Create<IFileSystem>();
        BaseItem.MediaSegmentManager ??= fixture.Create<IMediaSegmentManager>();
        BaseItem.ConfigurationManager ??= fixture.Create<IServerConfigurationManager>();
        Video.RecordingsManager ??= fixture.Create<IRecordingsManager>();

        _oldPrimary = new Movie
        {
            Id = _libraryManager.GetNewItemId(OldPrimaryPath, typeof(Movie)),
            Name = "Up",
            Path = OldPrimaryPath,
            LocalAlternateVersions = [AlternatePath]
        };

        _survivingPrimary = new Movie
        {
            Id = _libraryManager.GetNewItemId(SurvivingPrimaryPath, typeof(Movie)),
            Name = "Up",
            Path = SurvivingPrimaryPath,
            LocalAlternateVersions = [AlternatePath]
        };

        _alternate = new Movie
        {
            Id = _libraryManager.GetNewItemId(AlternatePath, typeof(Movie)),
            Name = "Up - 720p",
            Path = AlternatePath,
            OwnerId = _oldPrimary.Id
        };
        _alternate.SetPrimaryVersionId(_survivingPrimary.Id);

        itemRepositoryMock
            .Setup(i => i.RetrieveItem(It.IsAny<Guid>()))
            .Returns<Guid>(id => id.Equals(_oldPrimary.Id) ? _oldPrimary
                : id.Equals(_survivingPrimary.Id) ? _survivingPrimary
                : id.Equals(_alternate.Id) ? _alternate
                : null!);

        _linkedChildrenServiceMock
            .Setup(s => s.GetLinkedChildrenIds(_oldPrimary.Id, (int)LinkedChildType.LocalAlternateVersion))
            .Returns([_alternate.Id]);
        _linkedChildrenServiceMock
            .Setup(s => s.GetLinkedChildrenIds(_oldPrimary.Id, (int)LinkedChildType.LinkedAlternateVersion))
            .Returns([]);
        _linkedChildrenServiceMock
            .Setup(s => s.GetLinkedChildrenIds(_survivingPrimary.Id, (int)LinkedChildType.LocalAlternateVersion))
            .Returns([_alternate.Id]);
        _linkedChildrenServiceMock
            .Setup(s => s.GetLinkedChildrenIds(_survivingPrimary.Id, (int)LinkedChildType.LinkedAlternateVersion))
            .Returns([]);
        _linkedChildrenServiceMock
            .Setup(s => s.RerouteLinkedChildren(_oldPrimary.Id, _survivingPrimary.Id))
            .Returns([]);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.MediaSourceManager = _previousMediaSourceManager!;
        BaseItem.ItemRepository = _previousItemRepository!;
    }

    [Fact]
    public void DeleteItem_LocalAlternateAlreadyReassignedToAnotherPrimary_UpdatesOwnerIdWithoutPromoting()
    {
        _libraryManager.DeleteItem(_oldPrimary, new DeleteOptions { DeleteFileLocation = false }, false);

        Assert.Equal(_survivingPrimary.Id, _alternate.PrimaryVersionId);
        Assert.Equal(_survivingPrimary.Id, _alternate.OwnerId);

        _persistenceServiceMock.Verify(
            p => p.SaveItems(It.Is<IReadOnlyList<BaseItem>>(items => items.Count == 1 && items[0].Id.Equals(_alternate.Id)), It.IsAny<CancellationToken>()),
            Times.Once);
        _linkedChildrenServiceMock.Verify(
            s => s.RerouteLinkedChildren(_oldPrimary.Id, _survivingPrimary.Id),
            Times.Once);
        _persistenceServiceMock.Verify(
            p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(_oldPrimary.Id))),
            Times.Once);
    }
}
