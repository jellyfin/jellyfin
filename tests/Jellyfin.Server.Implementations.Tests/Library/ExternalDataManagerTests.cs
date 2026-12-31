using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Trickplay;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public sealed class ExternalDataManagerTests : IDisposable
{
    private readonly string _root;
    private readonly string _internalTrickplay;
    private readonly string _mediaTrickplay;

    public ExternalDataManagerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "jellyfin-external-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _internalTrickplay = Path.Combine(_root, "internal-trickplay");
        _mediaTrickplay = Path.Combine(_root, "x.trickplay");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void DeleteExternalItemFiles_MediaFileExists_KeepsMediaSideTrickplay()
    {
        var mediaFile = Path.Combine(_root, "x.mkv");
        File.WriteAllText(mediaFile, string.Empty);
        CreateTrickplayData();

        CreateManager().DeleteExternalItemFiles(CreateItem(mediaFile));

        Assert.True(Directory.Exists(_mediaTrickplay));
        Assert.False(Directory.Exists(_internalTrickplay));
    }

    [Fact]
    public void DeleteExternalItemFiles_MediaFileMissing_DeletesMediaSideTrickplay()
    {
        CreateTrickplayData();

        CreateManager().DeleteExternalItemFiles(CreateItem(Path.Combine(_root, "x.mkv")));

        Assert.False(Directory.Exists(_mediaTrickplay));
        Assert.False(Directory.Exists(_internalTrickplay));
    }

    [Fact]
    public void DeleteExternalItemFiles_MediaFolderExists_KeepsMediaSideTrickplay()
    {
        var mediaFolder = Path.Combine(_root, "x");
        Directory.CreateDirectory(mediaFolder);
        CreateTrickplayData();

        CreateManager().DeleteExternalItemFiles(CreateItem(mediaFolder));

        Assert.True(Directory.Exists(_mediaTrickplay));
        Assert.False(Directory.Exists(_internalTrickplay));
    }

    [Fact]
    public async Task DeleteExternalItemDataAsync_MediaFileExists_DeletesMediaSideTrickplay()
    {
        var mediaFile = Path.Combine(_root, "x.mkv");
        await File.WriteAllTextAsync(mediaFile, string.Empty, TestContext.Current.CancellationToken);
        CreateTrickplayData();

        await CreateManager().DeleteExternalItemDataAsync(CreateItem(mediaFile), TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(_mediaTrickplay));
        Assert.False(Directory.Exists(_internalTrickplay));
    }

    private static Movie CreateItem(string path)
    {
        return new Movie
        {
            Id = Guid.NewGuid(),
            Path = path
        };
    }

    private void CreateTrickplayData()
    {
        Directory.CreateDirectory(_mediaTrickplay);
        File.WriteAllText(Path.Combine(_mediaTrickplay, "0.jpg"), string.Empty);
        Directory.CreateDirectory(_internalTrickplay);
        File.WriteAllText(Path.Combine(_internalTrickplay, "0.jpg"), string.Empty);
    }

    private ExternalDataManager CreateManager()
    {
        IReadOnlyList<string> extractedDataPaths = [_internalTrickplay, _mediaTrickplay];

        var pathManager = new Mock<IPathManager>();
        pathManager.Setup(e => e.GetExtractedDataPaths(It.IsAny<BaseItem>())).Returns(extractedDataPaths);
        pathManager.Setup(e => e.GetTrickplayDirectory(It.IsAny<BaseItem>(), true)).Returns(_mediaTrickplay);

        return new ExternalDataManager(
            Mock.Of<IKeyframeManager>(),
            Mock.Of<IMediaSegmentManager>(),
            pathManager.Object,
            Mock.Of<ITrickplayManager>(),
            Mock.Of<IChapterManager>(),
            NullLogger<ExternalDataManager>.Instance);
    }
}
