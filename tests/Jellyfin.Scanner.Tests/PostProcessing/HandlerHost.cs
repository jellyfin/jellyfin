using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.MediaEncoding.Hls.Extractors;
using Jellyfin.Scanner.PostProcessing.Handlers.Audio;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// A scanned library and the handlers as they are registered, with mocks for what they call.
/// </summary>
internal sealed class HandlerHost : IAsyncDisposable
{
    public Mock<IChapterManager> Chapters { get; } = new();

    public Mock<ITrickplayManager> Trickplay { get; } = new();

    public Mock<IMediaSegmentManager> Segments { get; } = new();

    public Mock<ISubtitleEncoder> SubtitleEncoder { get; } = new();

    public Mock<ISubtitleManager> Subtitles { get; } = new();

    public Mock<IKeyframeManager> Keyframes { get; } = new();

    public Mock<ILyricManager> Lyrics { get; } = new();

    public Mock<ILoudnessMeter> Meter { get; } = new();

    public List<Mock<IKeyframeExtractor>> Extractors { get; } = [];

    /// <summary>
    /// Gets the streams that every file has.
    /// </summary>
    public List<MediaStream> Streams { get; } = [];

    public EncodingOptions Encoding { get; } = new();

    public RecordingQueue Queue { get; } = new();

    public PersistenceHost Library { get; private set; } = null!;

    public LibraryOptions Options => Library.LibraryManager.GetLibraryOptions(Library.LibraryManager.GetItemById(Library.LibraryId)!);

    public static async Task<HandlerHost> CreateAsync(CollectionType collectionType, params string[] files)
    {
        var host = new HandlerHost();
        host.Keyframes.Setup(k => k.GetKeyframeData(It.IsAny<Guid>())).Returns([]);
        host.Chapters.Setup(c => c.GetChapters(It.IsAny<Guid>())).Returns([]);
        var sources = new Mock<IMediaSourceManager>();
        sources.Setup(s => s.GetMediaStreams(It.IsAny<Guid>())).Returns(() => host.Streams);
        sources.Setup(s => s.GetMediaStreams(It.IsAny<MediaStreamQuery>())).Returns(() => host.Streams);

        var library = new FixtureLibrary("Library", collectionType, string.Join('\n', files));
        host.Library = await PersistenceHost.CreateAsync(library, services => services
            .AddSingleton(host.Chapters.Object)
            .AddSingleton(host.Trickplay.Object)
            .AddSingleton(host.Segments.Object)
            .AddSingleton(host.SubtitleEncoder.Object)
            .AddSingleton(host.Subtitles.Object)
            .AddSingleton(host.Keyframes.Object)
            .AddSingleton(host.Lyrics.Object)
            .AddSingleton(host.Meter.Object)
            .AddSingleton(sources.Object)
            .AddTransient(_ => host.Extractors.Select(e => e.Object))
            .AddSingleton<IPostProcessingQueue>(host.Queue));
        Mock.Get(host.Library.GetService<IServerConfigurationManager>()).Setup(c => c.GetConfiguration("encoding")).Returns(host.Encoding);
        await host.Library.ScanAsync();
        host.Queue.Jobs.Clear();
        return host;
    }

    public async Task<PostProcessingJobOutcome> HandleAsync(string jobType, BaseItem item, bool isFromScan = false, bool replaceExisting = false, CancellationToken cancellationToken = default)
    {
        var handler = Library.GetService<IEnumerable<IPostProcessingJobHandler>>().Single(h => h.JobType == jobType);
        var job = new PostProcessingJob { ItemId = item.Id, JobType = jobType, Priority = 30, CorrelationId = isFromScan ? Guid.NewGuid() : null, ReplaceExisting = replaceExisting };
        return await handler.HandleAsync(job, cancellationToken);
    }

    public ValueTask DisposeAsync() => Library.DisposeAsync();
}
