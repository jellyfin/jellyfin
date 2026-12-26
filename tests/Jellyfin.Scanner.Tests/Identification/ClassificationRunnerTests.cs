using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Video;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class ClassificationRunnerTests
{
    private static readonly ContainerKey _folder = ContainerKey.FromPath(ContainerKind.Folder, "/media/Folder");
    private static readonly ContainerKey _otherFolder = ContainerKey.FromPath(ContainerKind.Folder, "/media/Other");

    private readonly List<string> _calls = [];

    [Fact]
    public async Task Classifiers_RunInOrderAndKeepAllKinds()
    {
        var result = await RunAsync(
            Classifier(20, "Second", Candidate(MediaKind.Episode, 0.9, "Episode")),
            Classifier(10, "First", Candidate(MediaKind.Movie, 0.5, "Movie")),
            Classifier(30, "Third"));

        Assert.NotNull(result);
        Assert.Equal(["First", "Second", "Third"], _calls);
        Assert.Equal([("Second", MediaKind.Episode), ("First", MediaKind.Movie)], result.Candidates.Select(c => (c.ProviderName, c.Kind)));
        Assert.Equal(MediaKind.Episode, result.Best.Kind);
    }

    [Fact]
    public async Task SameKind_IsMergedWithLaterValuesFirst()
    {
        var first = Candidate(MediaKind.Movie, 0.5, "Path Name") with { Containers = [_folder] };
        var second = Candidate(MediaKind.Movie, 0.95, "Title") with { Containers = [_otherFolder] };

        var result = await RunAsync(
            Classifier(1, "Path", first with
            {
                Info = first.Info with { Year = 2009, AdditionalParts = ["/part"], ProviderIds = Ids(("Imdb", "tt1"), ("Tmdb", "1")) }
            }),
            Classifier(2, "Sidecar", second with
            {
                Info = second.Info with { IndexNumber = 3, ProviderIds = Ids(("imdb", "tt2"), ("Tvdb", "3")) }
            }));

        var candidate = Assert.Single(result!.Candidates);
        Assert.Equal(("Path", 0.95), (candidate.ProviderName, candidate.Confidence));
        Assert.Equal([_folder], candidate.Containers);
        Assert.Equal(("Title", 2009, 3), (candidate.Info.Name, candidate.Info.Year, candidate.Info.IndexNumber));
        Assert.Equal(["/part"], candidate.Info.AdditionalParts);
        Assert.Equal(["Imdb=tt2", "Tmdb=1", "Tvdb=3"], candidate.Info.ProviderIds.Select(i => $"{i.Key}={i.Value}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ConclusiveResult_StopsTheRun()
    {
        var file = File();
        var result = await RunAsync(
            Classifier(1, "First", Candidate(MediaKind.Movie, 0.5, "Movie")),
            new FakeClassifier(2, "Final", _calls, (_, _) => new IdentificationResult { File = file, Candidates = [Candidate(MediaKind.Video, 1, "Video")], IsConclusive = true }),
            Classifier(3, "Never"));

        Assert.Equal(["First", "Final"], _calls);
        Assert.Equal([MediaKind.Video, MediaKind.Movie], result!.Candidates.Select(c => c.Kind));
    }

    [Fact]
    public async Task NotAnItem_OverrulesEarlierCandidates()
    {
        var result = await RunAsync(
            Classifier(1, "First", Candidate(MediaKind.Movie, 1, "Movie")),
            new FakeClassifier(2, "Final", _calls, (f, _) => IdentificationResult.NotAnItem(f)),
            Classifier(3, "Never"));

        Assert.NotNull(result);
        Assert.Empty(result.Candidates);
        Assert.Equal(["First", "Final"], _calls);
    }

    [Fact]
    public async Task BrokenClassifier_IsSkipped()
    {
        var result = await RunAsync(
            new FakeClassifier(1, "Broken", _calls, (_, _) => throw new InvalidOperationException()),
            Classifier(2, "Working", Candidate(MediaKind.Movie, 1, "Movie")));

        Assert.Equal("Working", result!.Best.ProviderName);
    }

    [Fact]
    public async Task UnreadableFile_IsNotIdentifiedByOthers()
    {
        var result = await RunAsync(
            new FakeClassifier(1, "Offline", _calls, (_, _) => throw new IOException()),
            Classifier(2, "Never", Candidate(MediaKind.Movie, 1, "Movie")));

        Assert.Null(result);
        Assert.Equal(["Offline"], _calls);
    }

    [Fact]
    public async Task Cancellation_IsNotSwallowed()
    {
        using var cancellation = new CancellationTokenSource();
        var runner = CreateRunner(new FakeClassifier(1, "Cancelled", _calls, (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException();
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await runner.ClassifyAsync(File(), CreateContext(), cancellation.Token));
    }

    [Fact]
    public async Task NothingRecognised_IsNull()
        => Assert.Null(await RunAsync(Classifier(1, "First")));

    [Fact]
    public async Task RemovedFile_IsNotClassified()
    {
        var runner = CreateRunner(Classifier(1, "Never"));

        Assert.Null(await runner.ClassifyAsync(File() with { ChangeKind = FileChangeKind.Removed }, CreateContext(), TestContext.Current.CancellationToken));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task EmptyName_FallsBackToFileNameExceptForExtras()
    {
        var movie = await RunAsync(Classifier(1, "Movie", Candidate(MediaKind.Movie, 1, string.Empty)));
        var extra = await RunAsync(Classifier(1, "Extra", Candidate(MediaKind.Extra, 1, null)));

        Assert.Equal("Up (2009)", movie!.Best.Info.Name);
        Assert.Null(extra!.Best.Info.Name);
    }

    /// <summary>
    /// Whoever recognises a file, the next stages learn how it is stored. A classifier that knows better decides.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="kind">What the classifier takes it for.</param>
    /// <param name="found">What it says about the type.</param>
    /// <param name="expected">The type.</param>
    /// <param name="isShortcut">Whether it is only an address.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("/media/Up.iso", MediaKind.Movie, null, VideoType.Iso, false)]
    [InlineData("/media/Up.iso", MediaKind.Movie, VideoType.BluRay, VideoType.BluRay, false)]
    [InlineData("/media/Up.img", MediaKind.Extra, null, VideoType.Iso, false)]
    [InlineData("/media/Up.mkv", MediaKind.Episode, null, VideoType.VideoFile, false)]
    [InlineData("/media/Up.strm", MediaKind.Video, null, VideoType.VideoFile, true)]
    [InlineData("/media/Up.strm", MediaKind.Audio, null, null, true)]
    [InlineData("/media/Up.epub", MediaKind.Book, null, null, false)]
    public async Task HowTheFileIsStored_IsPartOfTheResult(string path, MediaKind kind, VideoType? found, VideoType? expected, bool isShortcut)
    {
        var candidate = new IdentificationCandidate { Kind = kind, Confidence = 1, Info = new ParsedMediaInfo { Name = "Up", VideoType = found } };

        var result = await CreateRunner(Classifier(1, "Plugin", candidate)).ClassifyAsync(File() with { Path = path }, CreateContext(), TestContext.Current.CancellationToken);

        Assert.Equal((expected, isShortcut), (result!.Best.Info.VideoType, result.Best.Info.IsShortcut));
    }

    [Fact]
    public async Task FolderThatCannotBeRead_IsLeftAsItIs()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/media/Up/VIDEO_TS/VTS_01_1.VOB");
        fileSystem.MakeUnreadable("/media/Up");

        var result = await CreateRunner(Classifier(1, "Plugin", Candidate(MediaKind.Movie, 1, "Up")))
            .ClassifyAsync(File() with { Path = "/media/Up", IsDirectory = true }, ScanContextFactory.Create(fileSystem, "/media", CollectionType.movies), TestContext.Current.CancellationToken);

        Assert.Null(result);
    }

    private static Dictionary<string, string> Ids(params (string Provider, string Id)[] ids) => ids.ToDictionary(i => i.Provider, i => i.Id);

    private static ScannedFile File() => new() { Path = "/media/Up (2009).mkv", LibraryId = Guid.Empty };

    private static ScanContext CreateContext() => ScanContextFactory.Create(new InMemoryFileSystem(), "/media", CollectionType.movies);

    private static IdentificationCandidate Candidate(MediaKind kind, double confidence, string? name)
        => new() { Kind = kind, Confidence = confidence, Info = new ParsedMediaInfo { Name = name } };

    private static ClassificationRunner CreateRunner(params IFileClassificationProvider[] classifiers)
    {
        var folders = new FolderReader(new ScanIgnoreRuleSet([], NullLogger<ScanIgnoreRuleSet>.Instance), NullLogger<FolderReader>.Instance);
        return new ClassificationRunner(classifiers, folders, new VideoTypeReader(folders, NullLogger<VideoTypeReader>.Instance), NullLogger<ClassificationRunner>.Instance);
    }

    private static async Task<IdentificationResult?> RunAsync(params IFileClassificationProvider[] classifiers)
        => await CreateRunner(classifiers)
            .ClassifyAsync(File(), CreateContext(), TestContext.Current.CancellationToken);

    private FakeClassifier Classifier(int order, string name, params IdentificationCandidate[] candidates)
        => new(order, name, _calls, (f, _) => candidates.Length == 0 ? null : new IdentificationResult { File = f, Candidates = candidates });

    private sealed class FakeClassifier(int order, string name, List<string> calls, Func<ScannedFile, ScanContext, IdentificationResult?> classify) : IFileClassificationProvider
    {
        public int Order => order;

        public string Name => name;

        public bool CanClassify(ScannedFile file, ScanContext context) => true;

        public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        {
            calls.Add(name);
            return ValueTask.FromResult(classify(file, context));
        }
    }
}
