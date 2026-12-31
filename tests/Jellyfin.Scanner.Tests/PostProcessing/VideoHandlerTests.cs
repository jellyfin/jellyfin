using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.MediaEncoding.Hls.Extractors;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Moq;
using Xunit;
using KeyframeData = Jellyfin.MediaEncoding.Keyframes.KeyframeData;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The handlers of the jobs for videos: what they do, and when they do nothing.
/// </summary>
[Collection(ServerHostTests.Name)]
public class VideoHandlerTests
{
    private const string File = "A (2000)/A (2000).mkv";

    [Theory]
    [InlineData(PostProcessingJobTypes.ChapterImages)]
    [InlineData(PostProcessingJobTypes.Trickplay)]
    [InlineData(PostProcessingJobTypes.MediaSegments)]
    [InlineData(PostProcessingJobTypes.Subtitles)]
    [InlineData(PostProcessingJobTypes.Keyframes)]
    public async Task ItemOrFileGone_IsSkipped(string jobType)
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        SetUpWork(host, movie);

        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(jobType, new Movie { Id = Guid.NewGuid() }, cancellationToken: TestContext.Current.CancellationToken));

        host.Library.Remove(File);
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(jobType, movie, cancellationToken: TestContext.Current.CancellationToken));

        host.Library.AddFile(File);
        Assert.Equal(PostProcessingJobOutcome.Completed, await host.HandleAsync(jobType, movie, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, PostProcessingJobOutcome.Completed)]
    [InlineData(false, PostProcessingJobOutcome.Retry)]
    public async Task ChapterImages_MissingImage_IsExtracted(bool succeeds, PostProcessingJobOutcome expected)
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        host.Options.EnableChapterImageExtraction = true;
        host.Library.AddFile("chapter.jpg");
        ChapterInfo[] chapters = [new() { ImagePath = host.Library.GetPath("chapter.jpg") }, new()];
        host.Chapters.Setup(c => c.GetChapters(movie.Id)).Returns(chapters);
        host.Chapters
            .Setup(c => c.RefreshChapterImages(It.Is<Video>(v => v.Id.Equals(movie.Id)), It.IsAny<IDirectoryService>(), chapters, true, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(succeeds);

        Assert.Equal(expected, await host.HandleAsync(PostProcessingJobTypes.ChapterImages, movie, cancellationToken: TestContext.Current.CancellationToken));

        // Nothing is left to do with an image for each chapter, unless a file gets lost.
        host.Chapters.Invocations.Clear();
        chapters[1].ImagePath = chapters[0].ImagePath;
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.ChapterImages, movie, cancellationToken: TestContext.Current.CancellationToken));

        host.Library.Remove("chapter.jpg");
        Assert.Equal(expected, await host.HandleAsync(PostProcessingJobTypes.ChapterImages, movie, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ChapterImages_TurnedOff_RemovesImages()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        host.Options.EnableChapterImageExtraction = false;
        ChapterInfo[] chapters = [new()];
        host.Chapters.Setup(c => c.GetChapters(movie.Id)).Returns(chapters);
        host.Chapters
            .Setup(c => c.RefreshChapterImages(It.IsAny<Video>(), It.IsAny<IDirectoryService>(), chapters, false, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.ChapterImages, movie, cancellationToken: TestContext.Current.CancellationToken));

        chapters[0].ImagePath = "/image.jpg";
        Assert.Equal(PostProcessingJobOutcome.Completed, await host.HandleAsync(PostProcessingJobTypes.ChapterImages, movie, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, 1, PostProcessingJobOutcome.Completed)]
    [InlineData(true, 0, PostProcessingJobOutcome.Retry)]
    [InlineData(false, 0, PostProcessingJobOutcome.Completed)]
    public async Task Trickplay_IsRefreshedWithoutReplacing(bool isEnabled, int resolutions, PostProcessingJobOutcome expected)
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        SetUpWork(host, movie);
        host.Options.EnableTrickplayImageExtraction = isEnabled;
        host.Trickplay.Setup(t => t.GetTrickplayResolutions(movie.Id)).ReturnsAsync(Enumerable.Range(0, resolutions).ToDictionary(i => i, _ => new TrickplayInfo()));

        Assert.Equal(expected, await host.HandleAsync(PostProcessingJobTypes.Trickplay, movie, cancellationToken: TestContext.Current.CancellationToken));

        host.Trickplay.Verify(t => t.RefreshTrickplayDataAsync(It.Is<Video>(v => v.Id.Equals(movie.Id)), false, host.Options, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// If the library has no trickplay images, the ones that are there are only removed.
    /// </summary>
    /// <param name="isEnabled">Whether the library has them.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Trickplay_AskedFor_IsReplaced(bool isEnabled)
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        SetUpWork(host, movie);
        host.Options.EnableTrickplayImageExtraction = isEnabled;

        await host.HandleAsync(PostProcessingJobTypes.Trickplay, movie, replaceExisting: true, cancellationToken: TestContext.Current.CancellationToken);

        host.Trickplay.Verify(t => t.RefreshTrickplayDataAsync(It.Is<Video>(v => v.Id.Equals(movie.Id)), isEnabled, host.Options, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("disc")]
    [InlineData("without video")]
    public async Task Trickplay_OfWhatCannotHaveIt_IsSkipped(string what)
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        SetUpWork(host, movie);
        movie = (Movie)host.Library.LibraryManager.GetItemById(movie.Id)!;
        switch (what)
        {
            case "short":
                movie.RunTimeTicks = TimeSpan.FromSeconds(1).Ticks;
                break;
            case "disc":
                movie.VideoType = VideoType.Dvd;
                break;
            default:
                host.Streams.Clear();
                break;
        }

        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Trickplay, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.Trickplay.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MediaSegments_AllProvidersDisabled_IsSkipped()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        SetUpWork(host, movie);

        await host.HandleAsync(PostProcessingJobTypes.MediaSegments, movie, cancellationToken: TestContext.Current.CancellationToken);
        host.Segments.Verify(s => s.RunSegmentPluginProviders(It.Is<BaseItem>(v => v.Id.Equals(movie.Id)), host.Options, false, It.IsAny<CancellationToken>()), Times.Once);

        host.Options.DisabledMediaSegmentProviders = ["INTROS"];
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.MediaSegments, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.Segments.Verify(s => s.RunSegmentPluginProviders(It.IsAny<BaseItem>(), It.IsAny<LibraryOptions>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Subtitles_InTheFile_AreExtracted()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        host.Streams.Add(new MediaStream { Type = MediaStreamType.Subtitle, Codec = "subrip", IsExternal = true });
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));

        host.Streams.Add(new MediaStream { Type = MediaStreamType.Subtitle, Codec = "subrip" });
        host.Encoding.EnableSubtitleExtraction = false;
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.SubtitleEncoder.VerifyNoOtherCalls();

        host.Encoding.EnableSubtitleExtraction = true;
        Assert.Equal(PostProcessingJobOutcome.Completed, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.SubtitleEncoder.Verify(e => e.ExtractAllExtractableSubtitles(It.Is<MediaSourceInfo>(s => s.Path == movie.Path), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Subtitles_ExtractionCancelled_IsNotDone()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        host.Streams.Add(new MediaStream { Type = MediaStreamType.Subtitle, Codec = "subrip" });
        using var cancellation = new CancellationTokenSource();
        host.SubtitleEncoder
            .Setup(e => e.ExtractAllExtractableSubtitles(It.IsAny<MediaSourceInfo>(), It.IsAny<CancellationToken>()))
            .Returns(() => cancellation.CancelAsync());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task Subtitles_OfMissingLanguage_AreDownloaded()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        host.Subtitles
            .Setup(s => s.SearchSubtitles(It.Is<SubtitleSearchRequest>(r => r.Language == "ger" && r.IsAutomated), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new RemoteSubtitleInfo { Id = "id" }]);

        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));

        host.Options.SubtitleDownloadLanguages = ["ger", "fre"];
        Assert.Equal(PostProcessingJobOutcome.Completed, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.Subtitles.Verify(s => s.DownloadSubtitles(It.Is<Video>(v => v.Id.Equals(movie.Id)), "id", It.IsAny<CancellationToken>()), Times.Once);

        host.Streams.Add(new MediaStream { Type = MediaStreamType.Subtitle, Codec = "subrip", IsExternal = true, Language = "ger" });
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Subtitles, movie, cancellationToken: TestContext.Current.CancellationToken));
        host.Subtitles.Verify(s => s.DownloadSubtitles(It.IsAny<Video>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Keyframes_FastExtractorComesFirst()
    {
        await using var host = await CreateAsync();
        var movie = host.Library.GetItem<Movie>(File);
        var order = new List<string>();
        var slow = AddExtractor(host, false, () => order.Add("slow"));
        var fast = AddExtractor(host, true, () => order.Add("fast"));
        KeyframeData? data = new(1, [1]);

        Assert.Equal(PostProcessingJobOutcome.Failed, await host.HandleAsync(PostProcessingJobTypes.Keyframes, movie, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(["fast", "slow"], order);

        fast.Setup(e => e.TryExtractKeyframes(movie.Id, movie.Path, out data)).Returns(true);
        slow.Invocations.Clear();
        Assert.Equal(PostProcessingJobOutcome.Completed, await host.HandleAsync(PostProcessingJobTypes.Keyframes, movie, cancellationToken: TestContext.Current.CancellationToken));
        slow.Verify(e => e.TryExtractKeyframes(It.IsAny<Guid>(), It.IsAny<string>(), out data), Times.Never);

        fast.Invocations.Clear();
        host.Keyframes.Setup(k => k.GetKeyframeData(movie.Id)).Returns([data]);
        Assert.Equal(PostProcessingJobOutcome.Skipped, await host.HandleAsync(PostProcessingJobTypes.Keyframes, movie, cancellationToken: TestContext.Current.CancellationToken));
        fast.Verify(e => e.TryExtractKeyframes(It.IsAny<Guid>(), It.IsAny<string>(), out data), Times.Never);
    }

    private static Task<HandlerHost> CreateAsync() => HandlerHost.CreateAsync(CollectionType.movies, File);

    private static Mock<IKeyframeExtractor> AddExtractor(HandlerHost host, bool isMetadataBased, Action onCall)
    {
        var extractor = new Mock<IKeyframeExtractor>();
        extractor.Setup(e => e.IsMetadataBased).Returns(isMetadataBased);
        KeyframeData? none = null;
        extractor.Setup(e => e.TryExtractKeyframes(It.IsAny<Guid>(), It.IsAny<string>(), out none)).Callback(onCall).Returns(false);
        host.Extractors.Add(extractor);
        return extractor;
    }

    // Something to do for each of the handlers.
    private static void SetUpWork(HandlerHost host, Movie movie)
    {
        ((Movie)host.Library.LibraryManager.GetItemById(movie.Id)!).RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        host.Streams.Add(new MediaStream { Type = MediaStreamType.Video });
        host.Streams.Add(new MediaStream { Type = MediaStreamType.Subtitle, Codec = "subrip" });
        host.Options.EnableChapterImageExtraction = true;
        host.Options.EnableTrickplayImageExtraction = true;
        host.Chapters.Setup(c => c.GetChapters(movie.Id)).Returns([new ChapterInfo()]);
        host.Chapters
            .Setup(c => c.RefreshChapterImages(It.IsAny<Video>(), It.IsAny<IDirectoryService>(), It.IsAny<IReadOnlyList<ChapterInfo>>(), true, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        host.Trickplay.Setup(t => t.GetTrickplayResolutions(movie.Id)).ReturnsAsync(new Dictionary<int, TrickplayInfo> { [320] = new() });
        host.Segments.Setup(s => s.GetSupportedProviders(It.IsAny<BaseItem>())).Returns([("Intros", "intros")]);
        KeyframeData? data = new(1, [1]);
        var extractor = new Mock<IKeyframeExtractor>();
        extractor.Setup(e => e.TryExtractKeyframes(movie.Id, movie.Path, out data)).Returns(true);
        host.Extractors.Add(extractor);
    }
}
