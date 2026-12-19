using System;
using System.Collections.Generic;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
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

/// <summary>
/// Covers <see cref="Video.HasStaleParent"/>: an alternate version that only survives in the
/// in-memory item cache because the folder it was first resolved under was removed must be
/// detected as stale, so the refresh re-resolves it instead of saving it with a dead
/// <c>ParentId</c> and failing with a foreign key violation on every scan (see #18787).
/// </summary>
public sealed class VideoStaleParentTests : IDisposable
{
    private const string AlternatePath = "/movies/Movie (2021)/Movie (2021) - Theatrical.mkv";

    private readonly Emby.Server.Implementations.Library.LibraryManager _libraryManager;
    private readonly Folder _libraryFolder;
    private readonly Folder _deletedFolder;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IMediaSourceManager? _previousMediaSourceManager;
    private readonly IItemRepository? _previousItemRepository;

    public VideoStaleParentTests()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        fixture.Freeze<Mock<IServerConfigurationManager>>()
            .Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        fixture.Freeze<Mock<IItemPersistenceService>>();
        var itemRepositoryMock = fixture.Freeze<Mock<IItemRepository>>();
        fixture.Freeze<Mock<IFileSystem>>()
            .Setup(f => f.GetFileInfo(It.IsAny<string>()))
            .Returns<string>(path => new FileSystemMetadata { FullName = path });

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

        _libraryFolder = new Folder
        {
            Name = "Movies",
            Path = "/movies",
            Id = _libraryManager.GetNewItemId("/movies", typeof(Folder))
        };

        // The movie folder as it was briefly resolved while files were still being copied;
        // it was removed when the folder re-resolved as a Movie, so it is gone from the database.
        _deletedFolder = new Folder
        {
            Name = "Movie (2021)",
            Path = "/movies/Movie (2021)",
            Id = _libraryManager.GetNewItemId("/movies/Movie (2021)", typeof(Folder))
        };

        itemRepositoryMock
            .Setup(i => i.RetrieveItem(It.IsAny<Guid>()))
            .Returns<Guid>(id => id.Equals(_libraryFolder.Id) ? _libraryFolder : null!);
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.MediaSourceManager = _previousMediaSourceManager!;
        BaseItem.ItemRepository = _previousItemRepository!;
    }

    [Fact]
    public void HasStaleParent_ParentDeleted_ReturnsTrue()
    {
        var staleAlternate = new Video
        {
            Name = "Movie (2021) - Theatrical",
            Path = AlternatePath,
            ParentId = _deletedFolder.Id,
            Id = _libraryManager.GetNewItemId(AlternatePath, typeof(Video))
        };

        Assert.True(Video.HasStaleParent(staleAlternate));
    }

    [Fact]
    public void HasStaleParent_ParentExists_ReturnsFalse()
    {
        var healthyAlternate = new Video
        {
            Name = "Movie (2021) - Theatrical",
            Path = AlternatePath,
            ParentId = _libraryFolder.Id,
            Id = _libraryManager.GetNewItemId(AlternatePath, typeof(Video))
        };

        Assert.False(Video.HasStaleParent(healthyAlternate));
    }

    [Fact]
    public void HasStaleParent_NoParent_ReturnsFalse()
    {
        var parentlessItem = new Video
        {
            Name = "Movie (2021) - Theatrical",
            Path = AlternatePath,
            ParentId = Guid.Empty,
            Id = _libraryManager.GetNewItemId(AlternatePath, typeof(Video))
        };

        Assert.False(Video.HasStaleParent(parentlessItem));
    }
}
