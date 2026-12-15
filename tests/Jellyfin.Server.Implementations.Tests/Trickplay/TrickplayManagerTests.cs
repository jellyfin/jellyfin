using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Implementations.Tests.Item;
using Jellyfin.Server.Implementations.Trickplay;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Trickplay;

public sealed class TrickplayManagerTests : SqliteDbTestFixture
{
    [Fact]
    public async Task DeleteTrickplayDataAsync_DisposesDbContext()
    {
        var contexts = new List<JellyfinDbContext>();
        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var context = CreateDbContext();
                contexts.Add(context);
                return context;
            });

        // Only the database context factory is used when deleting trickplay data.
        var trickplayManager = new TrickplayManager(
            NullLogger<TrickplayManager>.Instance,
            null!,
            null!,
            null!,
            null!,
            null!,
            factory.Object,
            null!,
            null!);

        await trickplayManager.DeleteTrickplayDataAsync(Guid.NewGuid(), CancellationToken.None);

        var context = Assert.Single(contexts);
        Assert.Throws<ObjectDisposedException>(() => context.Model);
    }
}

/// <summary>
/// Tests for RefreshTrickplayDataAsync recovery from aborted generation runs. A stopped
/// scheduled task leaves the write-permission marker (and its output directory) next to the
/// media file, and the refresh must regenerate instead of treating the folder as completed
/// tiles (#18948).
/// </summary>
public sealed class TrickplayManagerRefreshTests : SqliteDbTestFixture
{
    private readonly string _testDir;
    private readonly string _mediaTrickplayDir;

    public TrickplayManagerRefreshTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "jellyfin-trickplay-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_testDir, "media"));
        Directory.CreateDirectory(Path.Combine(_testDir, "app-temp"));
        _mediaTrickplayDir = Path.Combine(_testDir, "media-trickplay");
        Directory.CreateDirectory(_mediaTrickplayDir);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                Directory.Delete(_testDir, true);
            }
            catch (IOException)
            {
            }
        }

        base.Dispose(disposing);
    }

    private string MediaPath => Path.Combine(_testDir, "media", "movie.mp4");

    private Video CreateVideo()
    {
        File.WriteAllText(MediaPath, "fake media");

        var videoMock = new Mock<Video> { CallBase = false };
        videoMock.Object.Id = Guid.NewGuid();
        videoMock.Object.RunTimeTicks = TimeSpan.FromMinutes(1).Ticks;
        videoMock.SetupGet(v => v.Path).Returns(MediaPath);

        var videoStream = new MediaStream { Type = MediaStreamType.Video, Width = 320, Height = 180 };
        var mediaSource = new MediaSourceInfo
        {
            Id = videoMock.Object.Id.ToString(),
            Path = MediaPath,
            Container = "mp4",
            MediaStreams = new List<MediaStream> { videoStream }
        };

        videoMock.Setup(v => v.GetMediaStreams()).Returns(new List<MediaStream> { videoStream });
        videoMock.Setup(v => v.GetMediaSources(false)).Returns(new List<MediaSourceInfo> { mediaSource });
        return videoMock.Object;
    }

    private TrickplayManager CreateManager(Video video, Mock<IMediaEncoder> mediaEncoder)
    {
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(f => f.GetFiles(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>?>(), It.IsAny<bool>(), It.IsAny<bool>()))
            .Returns((string path, IReadOnlyList<string>? _, bool __, bool ___) => Directory
                .EnumerateFiles(path, "*.jpg")
                .Select(p => new FileSystemMetadata { FullName = p, Name = Path.GetFileName(p), Extension = ".jpg" })
                .ToList());
        fileSystem
            .Setup(f => f.MoveDirectory(It.IsAny<string>(), It.IsAny<string>()))
            .Callback((string source, string target) => Directory.Move(source, target));

        var imageEncoder = new Mock<IImageEncoder>();
        imageEncoder
            .Setup(e => e.GetImageSize(It.IsAny<string>()))
            .Returns(new ImageDimensions(320, 180));
        imageEncoder
            .Setup(e => e.CreateTrickplayTile(It.IsAny<ImageCollageOptions>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int?>()))
            .Callback((ImageCollageOptions options, int _, int __, int? ___) => File.WriteAllBytes(options.OutputPath, [1, 2, 3]))
            .Returns(18);

        var config = new Mock<IServerConfigurationManager>();
        config.Setup(c => c.Configuration).Returns(new ServerConfiguration());

        var pathManager = new Mock<IPathManager>();
        pathManager
            .Setup(p => p.GetTrickplayDirectory(It.IsAny<BaseItem>(), It.IsAny<bool>()))
            .Returns((BaseItem _, bool saveWithMedia) => saveWithMedia
                ? _mediaTrickplayDir
                : Path.Combine(_testDir, "local-trickplay"));

        var appPaths = new Mock<IApplicationPaths>();
        appPaths.Setup(a => a.TempDirectory).Returns(Path.Combine(_testDir, "app-temp"));

        return new TrickplayManager(
            NullLogger<TrickplayManager>.Instance,
            mediaEncoder.Object,
            fileSystem.Object,
            null!,
            config.Object,
            imageEncoder.Object,
            CreateDbContextFactory(),
            appPaths.Object,
            pathManager.Object);
    }

    private Mock<IMediaEncoder> CreateEncoder(Func<Task<string>> extractResult)
    {
        var mediaEncoder = new Mock<IMediaEncoder>();
        mediaEncoder
            .Setup(e => e.ExtractVideoImagesOnIntervalAccelerated(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<MediaSourceInfo>(),
                It.IsAny<MediaStream>(),
                It.IsAny<int>(),
                It.IsAny<TimeSpan>(),
                It.IsAny<bool>(),
                It.IsAny<bool>(),
                It.IsAny<int?>(),
                It.IsAny<int?>(),
                It.IsAny<ProcessPriorityClass?>(),
                It.IsAny<bool>(),
                It.IsAny<EncodingHelper>(),
                It.IsAny<CancellationToken>()))
            .Returns(extractResult);
        return mediaEncoder;
    }

    [Fact]
    public async Task RefreshTrickplayDataAsync_MarkerOnlyDirectory_RegeneratesInsteadOfImporting()
    {
        var video = CreateVideo();
        var outputDir = Path.Combine(_mediaTrickplayDir, "320 - 10x10");
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, ".jellyfin-trickplay"), string.Empty);

        var extractCalls = 0;
        var mediaEncoder = CreateEncoder(() =>
        {
            extractCalls++;
            var imagesDir = Path.Combine(_testDir, "images-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(imagesDir);
            File.WriteAllText(Path.Combine(imagesDir, "00001.jpg"), "fake image");
            return Task.FromResult(imagesDir);
        });
        var trickplayManager = CreateManager(video, mediaEncoder);

        await trickplayManager.RefreshTrickplayDataAsync(
            video,
            false,
            new LibraryOptions { SaveTrickplayWithMedia = true, EnableTrickplayImageExtraction = true },
            CancellationToken.None);

        Assert.Equal(1, extractCalls);

        await using var db = CreateDbContext();
        var info = await db.TrickplayInfos.SingleAsync(i => i.ItemId.Equals(video.Id));
        Assert.Equal(320, info.Width);
        Assert.Equal(1, info.ThumbnailCount);
    }

    [Fact]
    public async Task RefreshTrickplayDataAsync_CancelledGeneration_RemovesOutputDirectory()
    {
        var video = CreateVideo();
        var mediaEncoder = CreateEncoder(() => throw new OperationCanceledException("Scheduled task stopped"));
        var trickplayManager = CreateManager(video, mediaEncoder);

        await trickplayManager.RefreshTrickplayDataAsync(
            video,
            false,
            new LibraryOptions { SaveTrickplayWithMedia = true, EnableTrickplayImageExtraction = true },
            CancellationToken.None);

        Assert.False(Directory.Exists(Path.Combine(_mediaTrickplayDir, "320 - 10x10")));
    }
}
