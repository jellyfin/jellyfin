using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public class FolderRetentionTests
{
    [Fact]
    public void MissingPrimary_KeepsBothAlternatesUntilRestoration()
    {
        var primary = new Video { Id = Guid.NewGuid(), Path = "/A", LocalAlternateVersions = ["/B", "/C"] };
        var replacement = new Video { Path = "/B", LocalAlternateVersions = ["/C"] };
        var unrelated = new Video { Path = "/D" };

        var retained = Folder.GetRetainedAlternatePaths([primary], [replacement, unrelated]);

        Assert.NotNull(retained);
        Assert.Contains(replacement.Path, retained);
        Assert.Contains("/C", retained);
        Assert.DoesNotContain(unrelated.Path, retained);
        Assert.Null(Folder.GetRetainedAlternatePaths([primary], [primary, unrelated]));
    }

    [Fact]
    public void PresentPrimary_AllowsReclassificationAndDemotion()
    {
        var primary = new Video { Path = "/A", LocalAlternateVersions = ["/B", "/C"] };
        var replacement = new Video { Path = "/B", LocalAlternateVersions = ["/A", "/C"] };

        Assert.Null(Folder.GetRetainedAlternatePaths([primary], [new Folder { Path = "/A" }]));
        Assert.Null(Folder.GetRetainedAlternatePaths([primary], [replacement]));
    }

    [Fact]
    public async Task ValidateChildren_MissingPrimary_DoesNotPromoteOrRewriteVersions()
    {
        var folder = new ScanFolder { Id = Guid.NewGuid(), Path = "/movies" };
        var id = Guid.NewGuid();
        var a = new Video { Id = id, Path = "/movies/A", ParentId = folder.Id, LocalAlternateVersions = ["/movies/B", "/movies/C"] };
        var b = new Video { Id = Guid.NewGuid(), Path = "/movies/B", OwnerId = id, PrimaryVersionId = id };
        var c = new Video { Id = Guid.NewGuid(), Path = "/movies/C", OwnerId = id, PrimaryVersionId = id };
        var d = new Video { Id = Guid.NewGuid(), Path = "/movies/D" };
        var stored = new List<BaseItem> { a, b, c };
        var repository = new Mock<IItemRepository>(MockBehavior.Strict);
        repository.Setup(r => r.GetItemList(It.Is<InternalItemsQuery>(q => q.IncludeAlternateVersions))).Returns(stored);
        var media = new Mock<IMediaSourceManager>();
        media.Setup(m => m.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.File);
        // Any delete, owner update, reroute or second creation fails at the call site.
        var library = new Mock<ILibraryManager>(MockBehavior.Strict);
        library.Setup(l => l.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions { RemoveMissingItemsAutomatically = false });
        library.Setup(l => l.UpdateImagesAsync(It.IsAny<BaseItem>(), false)).Returns(Task.CompletedTask);
        library.Setup(l => l.CreateItems(It.Is<IReadOnlyList<BaseItem>>(items => items.Count == 1 && items[0] == d), folder, It.IsAny<CancellationToken>()))
            .Callback(() => stored.Add(d));
        var previousLibrary = BaseItem.LibraryManager;
        var previousRepository = BaseItem.ItemRepository;
        var previousLogger = BaseItem.Logger;
        var previousMedia = BaseItem.MediaSourceManager;
        var previousRecordings = Video.RecordingsManager;
        try
        {
            Video.RecordingsManager = Mock.Of<IRecordingsManager>();
            BaseItem.LibraryManager = library.Object;
            BaseItem.ItemRepository = repository.Object;
            BaseItem.MediaSourceManager = media.Object;
            BaseItem.Logger = NullLogger<BaseItem>.Instance;

            folder.Resolved = [new Video { Id = b.Id, Path = b.Path, LocalAlternateVersions = [c.Path] }, d];
            await folder.ScanAsync().ConfigureAwait(true);
            Assert.Contains(d, stored);
            AssertGroup();

            for (int scan = 0; scan < 2; scan++)
            {
                folder.Resolved = [new Video { Id = id, Path = a.Path, LocalAlternateVersions = [b.Path, c.Path] }, new Video { Id = d.Id, Path = d.Path }];
                await folder.ScanAsync().ConfigureAwait(true);
                AssertGroup();
            }

            library.Verify(l => l.UpdateImagesAsync(a, false), Times.Exactly(2));
        }
        finally
        {
            Video.RecordingsManager = previousRecordings;
            BaseItem.LibraryManager = previousLibrary;
            BaseItem.ItemRepository = previousRepository;
            BaseItem.MediaSourceManager = previousMedia;
            BaseItem.Logger = previousLogger;
        }

        void AssertGroup()
        {
            Assert.Collection(stored, item => Assert.Same(a, item), item => Assert.Same(b, item), item => Assert.Same(c, item), item => Assert.Same(d, item));
            Assert.Equal(id, a.Id);
            Assert.Equal(folder.Id, a.ParentId);
            Assert.Null(a.PrimaryVersionId);
            Assert.Equal([b.Path, c.Path], a.LocalAlternateVersions);
            Assert.All(new[] { b, c }, alternate =>
            {
                Assert.Equal(id, alternate.OwnerId);
                Assert.Equal(id, alternate.PrimaryVersionId);
            });
        }
    }

    private sealed class ScanFolder : Folder
    {
        public BaseItem[] Resolved { get; set; } = [];

        public override string GetClientTypeName() => nameof(Folder);

        public Task ScanAsync()
        {
            var directory = Mock.Of<IDirectoryService>();
            return ValidateChildrenInternal(new Progress<double>(), false, false, false, new MetadataRefreshOptions(directory), directory, TestContext.Current.CancellationToken);
        }

        protected override IEnumerable<BaseItem> GetNonCachedChildren(IDirectoryService directoryService) => Resolved;
    }
}
