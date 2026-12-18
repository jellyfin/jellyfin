using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ATL;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Identification.Tags;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

/// <summary>
/// Runs Stage 1 and Stage 2 as the server registers them, on files that only exist in memory.
/// </summary>
internal sealed class IdentificationHost : IDisposable
{
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _audio = new(StringComparer.Ordinal);
    private readonly ServiceProvider _services;
    private readonly string _rootPath;

    public IdentificationHost(CollectionType? collectionType, params IEnumerable<string> files)
        : this(Path.Combine(FixtureLibrary.MemoryRoot, "media", "Library"), collectionType, files)
    {
    }

    public IdentificationHost(string rootPath, CollectionType? collectionType, IEnumerable<string> files)
    {
        _rootPath = rootPath;
        FileSystem.AddDirectory(rootPath);
        foreach (var file in files)
        {
            FileSystem.AddFile(GetFullPath(file));
        }

        Context = ScanContextFactory.Create(FileSystem, rootPath, collectionType);

        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IFileSystem>(FileSystem);
        services.AddSingleton<NamingOptions>();
        services.AddSingleton<VideoListResolver>();
        services.AddSingleton(Mock.Of<IServerApplicationPaths>(p => p.RootFolderPath == "/server/root"));
        services.AddSingleton(Mock.Of<IImageProcessor>(p => p.SupportedInputFormats == new[] { "jpg", "jpeg", "png" }));
        services.AddScanner();
        services.AddSingleton(new SidecarHintReader(p => _texts.GetValueOrDefault(p, string.Empty), NullLogger<SidecarHintReader>.Instance));
        services.AddSingleton(new AudioTagReader(OpenTrack, NullLogger<AudioTagReader>.Instance));
        _services = services.BuildServiceProvider();
    }

    public InMemoryFileSystem FileSystem { get; } = new();

    public ScanContext Context { get; }

    /// <summary>
    /// Gets the audio files whose tags were read.
    /// </summary>
    public List<string> OpenedTracks { get; } = [];

    public void Dispose() => _services.Dispose();

    public IdentificationHost WithText(string path, string content)
    {
        _texts[GetFullPath(path)] = content;
        return this;
    }

    public IdentificationHost WithTags(string path, params (string Frame, string Value)[] frames)
    {
        _audio[GetFullPath(path)] = Id3Tag.Create(frames);
        return this;
    }

    public string GetFullPath(string relativePath) => Path.Combine(_rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Identifies all files of the library.
    /// </summary>
    /// <returns>The files with their results, ordered by path.</returns>
    public async Task<List<(ScannedFile File, IdentificationResult? Result)>> RunAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var runner = _services.GetRequiredService<ClassificationRunner>();
        var results = new List<(ScannedFile File, IdentificationResult? Result)>();
        await foreach (var file in _services.GetRequiredService<IFileScanProvider>().ScanAsync(Context.Root, Context, cancellationToken))
        {
            results.Add((file, await runner.ClassifyAsync(file, Context, cancellationToken)));
        }

        return results.OrderBy(r => r.File.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Identifies all files and describes the items found.
    /// </summary>
    /// <returns>One line per candidate, as in <c>Episode | Show/S01E01.mkv | Show S01E01 | Season: 1 | In: Series(Show)</c>.</returns>
    public async Task<IEnumerable<string>> DescribeAsync()
        => (await RunAsync()).SelectMany(r => r.Result?.Candidates ?? [], (r, c) => Describe(r.File, c, r.Result!.IsAmbiguous));

    /// <summary>
    /// Identifies a library with a single file.
    /// </summary>
    /// <returns>The best candidate.</returns>
    public async Task<IdentificationCandidate> GetBestAsync(string path)
        => Assert.Single(await RunAsync(), r => r.File.Path == GetFullPath(path)).Result!.Best;

    public string GetRelativePath(string path) => Path.GetRelativePath(_rootPath, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Describes a container key. A container without a folder is shown as <c>parent#name</c>.
    /// </summary>
    /// <param name="container">The key.</param>
    /// <returns>The path relative to the library root.</returns>
    public string GetContainerPath(ContainerKey container)
    {
        var parts = container.Key.Split('\u001F');
        parts[0] = Path.IsPathRooted(parts[0])
            ? GetRelativePath(parts[0])
            : parts[0].Replace(Context.Root.LibraryId.ToString("N", CultureInfo.InvariantCulture), "library", StringComparison.OrdinalIgnoreCase);
        return string.Join('#', parts);
    }

    private Track OpenTrack(string path)
    {
        OpenedTracks.Add(GetRelativePath(path));
        return new Track(new MemoryStream(_audio.GetValueOrDefault(path, [])), ".mp3");
    }

    private string Describe(ScannedFile file, IdentificationCandidate candidate, bool isAmbiguous)
    {
        var info = candidate.Info;
        var line = new StringBuilder($"{candidate.Kind} | {GetRelativePath(file.Path)} | {info.Name}");
        Add("Year", info.Year);
        Add("Date", info.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("Series", info.SeriesName);
        Add("Season", info.ParentIndexNumber);
        Add("Index", info.IndexNumber);
        Add("End", info.IndexNumberEnd);
        Add("Extra", info.ExtraType);
        Add("3D", info.Video3DFormat);
        Add("Stub", info.StubType);
        AddList("Parts", info.AdditionalParts.Select(GetRelativePath));
        AddList("Versions", info.AlternateVersions.Select(GetRelativePath));
        AddList("Ids", info.ProviderIds.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => $"{i.Key}={i.Value}"));
        AddList("In", candidate.Containers.Select(c => $"{c.Kind}({GetContainerPath(c)})"));
        Add("Confidence", isAmbiguous ? candidate.Confidence.ToString(CultureInfo.InvariantCulture) : null);
        return line.ToString();

        void Add(string name, object? value)
        {
            if (value is not null)
            {
                line.Append(CultureInfo.InvariantCulture, $" | {name}: {value}");
            }
        }

        void AddList(string name, IEnumerable<string> values) => Add(name, string.Join(", ", values) is { Length: > 0 } text ? text : null);
    }
}
