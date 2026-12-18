using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

/// <summary>
/// Compares what Stage 2 finds in the fixture libraries with the items the legacy scanner creates for them.
/// </summary>
public class FixtureLibraryIdentificationTests
{
    private static readonly string[] _containerTypes = ["BoxSet", "Folder", "MusicAlbum", "MusicArtist", "PhotoAlbum", "Season", "Series"];

    // Set by later stages, or not part of the classification.
    private static readonly string[] _laterFields = ["Genres", "Studios", "VideoType"];

    public static TheoryData<string> LibraryNames => [.. FixtureLibrary.All.Select(l => l.Name)];

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task Items_MatchLegacyScanner(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        using var host = CreateHost(library);

        var found = (await host.RunAsync())
            .Where(r => r.Result is { Candidates.Count: > 0 })
            .Select(r => Format(host, r.File, r.Result!.Best));

        var expected = library.ExpectedItems
            .Where(l => !_containerTypes.Contains(l.Split(" | ")[0]))
            .Select(RemoveLaterFields);

        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task Containers_MatchLegacyScanner(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        using var host = CreateHost(library);

        var found = (await host.RunAsync())
            .SelectMany(r => r.Result!.Candidates.SelectMany(c => c.Containers))
            .Where(c => c.Kind != ContainerKind.ExtrasOwner)
            .Select(c => $"{c.Kind} {host.GetContainerPath(c)}")
            .Distinct();

        var expected = library.ExpectedItems
            .Where(l => _containerTypes.Contains(l.Split(" | ")[0]))

            // The folder has no media in it, and the new scanner starts with the media.
            .Where(l => !l.Contains("Path: Partial Download (2022)", StringComparison.Ordinal))
            .Select(FormatContainer)

            // The legacy scanner cannot put the files of an audiobook together.
            .Select(c => c == "Folder Audiobooks/Dune Audiobook" ? "AudioBook Audiobooks/Dune Audiobook" : c);

        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EveryFile_IsIdentified()
    {
        foreach (var library in FixtureLibrary.All)
        {
            using var host = CreateHost(library);

            Assert.All(await host.RunAsync(), r => Assert.NotNull(r.Result));
        }
    }

    private static IdentificationHost CreateHost(FixtureLibrary library)
        => new IdentificationHost(library.RootPath, library.CollectionType, library.Files)
            .WithText(
                "Inception (2010)/movie.nfo",
                "<movie><title>Inception</title><year>2010</year><uniqueid type=\"imdb\">tt1375666</uniqueid><tmdbid>27205</tmdbid></movie>")
            .WithText(
                "Breaking Bad (2008)/Season 01/Breaking Bad S01E01.nfo",
                "<episodedetails><title>Pilot</title><season>1</season><episode>1</episode><uniqueid type=\"tvdb\">349232</uniqueid></episodedetails>");

    private static string RemoveLaterFields(string line)
    {
        var fields = line.Split(" | ").Where(f => !_laterFields.Contains(f.Split(": ")[0]));

        // An extra takes over the year of its owner later.
        return string.Join(" | ", line.Contains(" | Owner: ", StringComparison.Ordinal) ? fields.Where(f => !f.StartsWith("Year: ", StringComparison.Ordinal)) : fields);
    }

    private static string FormatContainer(string line)
    {
        var fields = line.Split(" | ");
        return $"{fields[0]} {Find("Path") ?? $"{Find("Parent")}#{Find("Index")}"}";

        string? Find(string name) => fields.FirstOrDefault(f => f.StartsWith(name + ": ", StringComparison.Ordinal))?[(name.Length + 2)..];
    }

    private static string Format(IdentificationHost host, ScannedFile file, IdentificationCandidate candidate)
    {
        var info = candidate.Info;
        var isExtra = candidate.Kind == MediaKind.Extra;
        var isAudioBook = candidate.Kind == MediaKind.AudioBook;
        var type = !isExtra ? candidate.Kind.ToString() : info.ExtraType == ExtraType.Trailer ? "Trailer" : "Video";
        var parent = candidate.Containers.LastOrDefault(c => !c.Key.Contains('\u001F', StringComparison.Ordinal));

        var fields = new List<string> { type, "Path: " + host.GetRelativePath(file.Path), "Name: " + (info.Name ?? info.ExtraType.ToString()) };
        Add(isExtra ? "Owner" : "Parent", parent is null ? null : host.GetContainerPath(parent));
        Add("Extra", info.ExtraType?.ToString());
        Add("Year", isExtra ? null : info.Year?.ToString(CultureInfo.InvariantCulture));
        Add("Parts", JoinPaths(info.AdditionalParts));
        Add("Versions", JoinPaths(info.AlternateVersions));
        Add("3D", info.Video3DFormat?.ToString());
        Add("Season", info.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture));

        // The legacy scanner does not number the chapters of an audiobook.
        Add("Index", isAudioBook ? null : info.IndexNumber?.ToString(CultureInfo.InvariantCulture));
        Add("IndexEnd", info.IndexNumberEnd?.ToString(CultureInfo.InvariantCulture));
        Add("Ids", string.Join(", ", info.ProviderIds.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => $"{i.Key}={i.Value}")));
        return string.Join(" | ", fields);

        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                fields.Add($"{name}: {value}");
            }
        }

        string JoinPaths(IReadOnlyList<string> paths) => string.Join(", ", paths.Select(host.GetRelativePath));
    }
}
