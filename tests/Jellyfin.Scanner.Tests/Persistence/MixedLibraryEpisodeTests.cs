using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// A library without a type can hold anything, so the folders, the file names and the NFO files have to tell what an episode is
/// and which series and season it belongs to. That has to work for a single episode, and without asking anyone online.
/// </summary>
/// <remarks>
/// The layouts follow https://jellyfin.org/docs/general/server/media/shows and https://jellyfin.org/docs/general/server/metadata/nfo.
/// An expected episode is written as <c>series [folder] > season [folder] > numbers</c>.
/// </remarks>
[Collection(ServerHostTests.Name)]
public class MixedLibraryEpisodeTests
{
    private const string Movie = "Alien (1979)/Alien (1979).mkv";
    private const string EpisodeNfo = "<episodedetails><title>Serenity</title><showtitle>Firefly</showtitle><season>1</season><episode>1</episode></episodedetails>";
    private const string EpisodeNfoWithoutSeries = "<episodedetails><title>Serenity</title><season>1</season><episode>1</episode></episodedetails>";

    private readonly ConcurrentQueue<string> _searches = new();

    [Theory]
    [InlineData("Firefly (2002)/Season 01/Firefly S01E01.mkv", "Firefly [Firefly (2002)] > 1 [Firefly (2002)/Season 01] > 1")]
    [InlineData("Firefly (2002)/Season 1/Firefly (2002) S01E01 Serenity.mkv", "Firefly [Firefly (2002)] > 1 [Firefly (2002)/Season 1] > 1")]
    [InlineData("Firefly (2002) [imdbid-tt0303461]/Season 01/Firefly S01E01.mkv", "Firefly [Firefly (2002) [imdbid-tt0303461]] > 1 [Firefly (2002) [imdbid-tt0303461]/Season 01] > 1")]
    [InlineData("Firefly/Season 01 [tvdbid-10]/S01E01 [tvdbid-11].mkv", "Firefly [Firefly] > 1 [Firefly/Season 01 [tvdbid-10]] > 1")]
    [InlineData("Firefly/Season 01/Firefly S01E01-E02.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1-2")]
    [InlineData("Firefly/Season 00/Firefly S00E01.mkv", "Firefly [Firefly] > 0 [Firefly/Season 00] > 1")]
    [InlineData("Firefly/Season 00/Some Special.mkv", "Firefly [Firefly] > 0 [Firefly/Season 00] > ")]
    [InlineData("Firefly/Season 01/Firefly S01E01.3d.ftab.mp4", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/Firefly.S01E01.1080p.WEB.x264-GRP.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/Firefly 1x01.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/S01E01.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/Episode 1.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/01 - Serenity.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/01.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly/Season 01/Firefly S01E01/Firefly S01E01.mkv", "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Daily/Season 2023/Daily 2023-07-14.mkv", "Daily [Daily] > 2023 [Daily/Season 2023] > ")]
    [InlineData("Shows/Firefly/Season 01/Firefly S01E01.mkv", "Firefly [Shows/Firefly] > 1 [Shows/Firefly/Season 01] > 1")]
    public Task SeasonFolder_IdentifiesTheEpisode(string file, string expected) => AssertEpisodeAsync(expected, [file]);

    [Theory]
    [InlineData("Firefly/Season 01/Firefly S01E01 Part 1.mkv", "Firefly/Season 01/Firefly S01E01 Part 2.mkv")]
    [InlineData("Firefly/Season 01/Firefly S01E01-part-1.mkv", "Firefly/Season 01/Firefly S01E01-part-2.mkv")]
    [InlineData("Firefly/Season 01/Firefly S01E01 - 1080p.mkv", "Firefly/Season 01/Firefly S01E01 - 720p.mkv", "Firefly/Season 01/Firefly S01E01 - Extended.mkv")]
    [InlineData("Firefly/Season 01/Firefly S01E01 Title.avi", "Firefly/Season 01/Firefly S01E01 Title.ja.ass", "Firefly/Season 01/Firefly S01E01 Title.commentary.ja.aac")]
    [InlineData("Firefly/Season 01/Firefly S01E01.mkv", "Firefly/Season 01/Firefly S01E01-thumb.jpg", "Firefly/Season 01/cover.jpg", "Firefly/cover.jpg")]
    [InlineData("Firefly/Season 01/Firefly S01E01.mkv", "Firefly/Season 01/trailers/trailer1.mp4", "Firefly/Season 01/theme-music/OP.mp3", "Firefly/Season 01/backdrops/Intro.mkv", "Firefly/interviews/Director.mp4")]
    [InlineData("Firefly/Season 01/Firefly S01E01.mkv", "Firefly/Season 01/sample.mp4", "Firefly/Season 01/Making of Firefly-behindthescenes.mp4")]
    public Task FilesOfTheEpisode_AreNoEpisodes(params string[] files)
        => AssertEpisodeAsync("Firefly [Firefly] > 1 [Firefly/Season 01] > 1", files);

    [Theory]
    [InlineData("Firefly/Firefly S01E01.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly S01E01-E02.mkv", "Firefly [Firefly] > 1 [-] > 1-2")]
    [InlineData("Firefly/Firefly 1x01.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Shows/Firefly/Firefly S01E01.mkv", "Firefly [Shows/Firefly] > 1 [-] > 1")]
    public Task SeriesNfo_IdentifiesTheEpisode(string file, string expected)
        => AssertEpisodeAsync(expected, [file], (Path.GetDirectoryName(file) + "/tvshow.nfo", "<tvshow><title>Firefly</title></tvshow>"));

    [Fact]
    public Task SeriesAndSeasonNfo_IdentifyTheEpisode()
        => AssertEpisodeAsync(
            "Firefly [Firefly] > 1 [Firefly/Book One] > 1",
            ["Firefly/Book One/01.mkv"],
            ("Firefly/tvshow.nfo", "<tvshow><title>Firefly</title></tvshow>"),
            ("Firefly/Book One/season.nfo", "<season><seasonnumber>1</seasonnumber></season>"));

    [Fact]
    public Task SeasonNfo_IdentifiesTheEpisode()
        => AssertEpisodeAsync(
            "Firefly [Firefly] > 1 [Firefly/Book One] > 1",
            ["Firefly/Book One/Firefly S01E01.mkv"],
            ("Firefly/Book One/season.nfo", "<season><seasonnumber>1</seasonnumber></season>"));

    [Fact]
    public async Task SeasonNfoBetweenMovies_DoesNotMakeThemEpisodes()
    {
        await using var host = await CreateAsync("Films/Book One/Firefly S01E01.mkv", "Films/Seven (1995)/Seven (1995).mkv");
        host.AddText("Films/Book One/season.nfo", "<season><seasonnumber>1</seasonnumber></season>");

        await host.ScanAsync();

        Assert.Equal(["Firefly [-] > 1 [-] > 1", "Movie Films/Seven (1995)/Seven (1995).mkv"], Describe(host));
    }

    [Theory]
    [InlineData("tvshow.nfo")]
    [InlineData("TVShow.nfo")]
    public async Task SeriesNfo_IsFoundByAScanOfOneFolder(string name)
    {
        await using var host = await CreateAsync($"Firefly/{name}", "Firefly/Unaired/Pilot.mkv");
        await host.ScanAsync();

        host.AddFile("Firefly/Unaired/Serenity.mkv", 5555);
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Firefly/Unaired")] });

        Assert.Equal(2, host.GetItems().OfType<Episode>().Count());
        Assert.Equal("Alien (1979)", Assert.Single(host.GetItems().OfType<Movie>()).Name);
    }

    // Nobody can tell then what is in it.
    [Fact]
    public async Task FolderBelowOneThatCannotBeRead_KeepsItsEpisodes()
    {
        await using var host = await CreateAsync("Firefly/tvshow.nfo", "Firefly/Unaired/Pilot.mkv", "Firefly/Unaired/Serenity.mkv");
        await host.ScanAsync();
        var ids = host.GetItems().OfType<Episode>().Select(i => i.Id).Order().ToList();
        Assert.Equal(2, ids.Count);

        host.FileSystem.MakeUnreadable(host.GetPath("Firefly"));
        host.Remove("Firefly/Unaired/Serenity.mkv");

        // It logs that it cannot read the folder, which the host does not allow.
        var request = new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Firefly/Unaired")] };
        Assert.Equal(ScanStatus.Completed, (await host.Scanner.RunAsync(request, null, CancellationToken.None)).Status);

        Assert.Contains(host.GetItems().OfType<Episode>(), e => e.Path == host.GetPath("Firefly/Unaired/Pilot.mkv") && ids.Contains(e.Id));
        Assert.Equal("Alien (1979)", Assert.Single(host.GetItems().OfType<Movie>()).Name);
    }

    // A season has a series around it, but not every folder that has one in it is that series.
    [Theory]
    [InlineData("Films/Aliens (1986).mkv | Films/Seven (1995).mkv | Films/Book One/Firefly S01E01.mkv | Films/Book One/season.nfo", "Firefly [-] > 1 [-] > 1 | Movie Films/Aliens (1986).mkv | Movie Films/Seven (1995).mkv")]
    [InlineData("TV/Firefly/Firefly S01E01.mkv | TV/Firefly/tvshow.nfo | TV/Firefly/season.nfo", "Firefly [TV/Firefly] > 1 [-] > 1")]
    [InlineData("TV/Firefly/Firefly S01E01.mkv | TV/Firefly/season.nfo", "Firefly [TV/Firefly] > 1 [-] > 1")]
    [InlineData("Downloads/Fargo S01E01.mkv | Downloads/Lost S01E01.mkv | Downloads/Book One/Firefly S01E01.mkv | Downloads/Book One/season.nfo", "Fargo [-] > 1 [-] > 1 | Firefly [-] > 1 [-] > 1 | Lost [-] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly S00E01.mkv | Firefly/Firefly-trailer.mkv | Firefly/Book One/Firefly S01E01.mkv | Firefly/Book One/season.nfo", "Firefly [Firefly] > 0 [-] > 1 | Firefly [Firefly] > 1 [Firefly/Book One] > 1")]
    [InlineData("Firefly/Book One/01.mkv | Firefly/Book One/season.nfo | Firefly/Making of/a.txt", "Firefly [Firefly] > 1 [Firefly/Book One] > 1")]
    public async Task SeasonNfo_OnlyMakesTheFolderAroundItASeriesIfNothingElseIsInIt(string files, string expected)
    {
        await using var host = await CreateAsync();
        foreach (var file in files.Split(" | "))
        {
            host.AddText(file, Path.GetFileName(file) switch
            {
                "season.nfo" => "<season><seasonnumber>1</seasonnumber></season>",
                "tvshow.nfo" => "<tvshow><title>Firefly</title></tvshow>",
                _ => string.Empty
            });
        }

        await host.ScanAsync();

        Assert.Equal(expected.Split(" | "), Describe(host));
    }

    [Fact]
    public async Task SeasonNfo_AddedNextToMovies_LeavesThemAlone()
    {
        await using var host = await CreateAsync("Films/Aliens (1986).mkv", "Films/Seven (1995).mkv");
        await host.ScanAsync();
        var ids = host.GetItems().Select(i => i.Id).ToList();

        host.AddFile("Films/Book One/Firefly S01E01.mkv", 5555);
        host.AddText("Films/Book One/season.nfo", "<season><seasonnumber>1</seasonnumber></season>");
        await host.ScanAsync();
        await host.ScanAsync(ScanMode.ScanAll);

        Assert.Empty(ids.Except(host.GetItems().Select(i => i.Id)));
        Assert.Equal(["Firefly [-] > 1 [-] > 1", "Movie Films/Aliens (1986).mkv", "Movie Films/Seven (1995).mkv"], Describe(host));
    }

    [Theory]
    [InlineData("Firefly/Serenity.mkv", EpisodeNfo, "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly S01E01.mkv", EpisodeNfo, "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly S01E01.mkv", EpisodeNfoWithoutSeries, "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Serenity.mkv", EpisodeNfoWithoutSeries, "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Serenity.mkv", EpisodeNfo + "<episodedetails><title>The Train Job</title><showtitle>Firefly</showtitle><season>1</season><episode>2</episode></episodedetails>", "Firefly [Firefly] > 1 [-] > 1-2")]
    [InlineData("Firefly/Season 01/Serenity.mkv", EpisodeNfoWithoutSeries, "Firefly [Firefly] > 1 [Firefly/Season 01] > 1")]
    [InlineData("Firefly.S01E01.1080p.WEB.x264/Firefly.S01E01.1080p.WEB.x264.mkv", EpisodeNfo, "Firefly [-] > 1 [-] > 1")]
    [InlineData("Firefly.S01E01.1080p.WEB.x264/abc.mkv", EpisodeNfoWithoutSeries, "Firefly [-] > 1 [-] > 1")]
    [InlineData("Serenity.mkv", EpisodeNfo, "Firefly [-] > 1 [-] > 1")]
    public Task EpisodeNfo_IdentifiesTheEpisode(string file, string content, string expected)
        => AssertEpisodeAsync(expected, [file], (Path.ChangeExtension(file, ".nfo"), content));

    // Neither a season folder nor an NFO file: only the names of the file and its folder are left.
    [Theory]
    [InlineData("Firefly/Firefly S01E01.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly (2002)/Firefly (2002) S01E01 Serenity.mkv", "Firefly [Firefly (2002)] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly - S01E01 - Serenity.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly S01E01-E02.mkv", "Firefly [Firefly] > 1 [-] > 1-2")]
    [InlineData("Firefly/Firefly S00E01.mkv", "Firefly [Firefly] > 0 [-] > 1")]
    [InlineData("Firefly/S01E01.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Firefly/Firefly 1x01.mkv", "Firefly [Firefly] > 1 [-] > 1")]
    [InlineData("Shows/Firefly/Firefly S01E01.mkv", "Firefly [Shows/Firefly] > 1 [-] > 1")]
    [InlineData("Firefly.S01E01.1080p.WEB.x264/Firefly.S01E01.1080p.WEB.x264.mkv", "Firefly [-] > 1 [-] > 1")]
    [InlineData("Firefly S01E01.mkv", "Firefly [-] > 1 [-] > 1")]
    [InlineData("Downloads/Firefly S01E01.mkv", "Firefly [-] > 1 [-] > 1")]
    [InlineData("Doctor Who (2005)/Doctor.Who.2005.S01E01.mkv", "Doctor Who [Doctor Who (2005)] > 1 [-] > 1")]
    [InlineData("The Office (US)/The.Office.US.1x01.mkv", "The Office (US) [The Office (US)] > 1 [-] > 1")]
    public Task Names_IdentifyTheEpisode(string file, string expected) => AssertEpisodeAsync(expected, [file]);

    [Theory]
    [InlineData("Alien.mkv")]
    [InlineData("1917 (2019)/1917 (2019).mkv")]
    [InlineData("Seven (1995)/Seven (1995) 1920x1080.mkv")]
    [InlineData("Fantastic 4 (2005)/Fantastic 4 (2005).mkv")]
    public Task OtherNames_AreMovies(string file) => AssertEpisodeAsync("Movie " + file, [file]);

    [Fact]
    public Task MovieNfo_WinsAgainstTheName()
        => AssertEpisodeAsync("Movie Firefly/Firefly S01E01.mkv", ["Firefly/Firefly S01E01.mkv"], ("Firefly/Firefly S01E01.nfo", "<movie><title>Firefly</title></movie>"));

    // There are movies with such names, so here it is fine to ask online.
    [Theory]
    [InlineData("8x10 (2009)/8x10 (2009).mkv")]
    [InlineData("12x12 Tatami (2012)/12x12 Tatami (2012).mkv")]
    [InlineData("Seven (1995)/Seven (1995) 16x9.mkv")]
    public async Task MovieNamedLikeAnEpisode_IsAMovie(string file)
    {
        await using var host = await CreateAsync(file);

        await host.ScanAsync();

        Assert.Equal(["Movie " + file], Describe(host));
    }

    // Both a movie and an episode can have several versions, but they are grouped by different rules.
    [Theory]
    [InlineData("Firefly/Firefly - S01E01 - Serenity.mkv | Firefly/Firefly - S01E02 - The Train Job.mkv | Firefly/Firefly - Unaired Pilot.mkv", "Firefly [Firefly] > 1 [-] > 1 | Firefly [Firefly] > 1 [-] > 2 | Movie Firefly/Firefly - Unaired Pilot.mkv")]
    [InlineData("Firefly S01E01/Firefly S01E01 - 720p.mkv | Firefly S01E01/Firefly S01E01.mkv", "Firefly [-] > 1 [-] > 1")]
    [InlineData("Firefly S01E01/Firefly S01E01-E02.mkv | Firefly S01E01/Firefly S01E01.mkv", "Firefly [-] > 1 [-] > 1 | Firefly [-] > 1 [-] > 1-2")]
    [InlineData("Downloads/Firefly 1x01 - 720p.mkv | Downloads/Firefly S01E01.mkv", "Firefly [-] > 1 [-] > 1")]
    [InlineData("Films/Book One/Firefly S01E01 - 720p.mkv | Films/Book One/Firefly S01E01.mkv | Films/Book One/season.nfo | Films/Seven (1995)/Seven (1995).mkv", "Firefly [-] > 1 [-] > 1 | Movie Films/Seven (1995)/Seven (1995).mkv")]
    [InlineData("Downloads/Doctor Who (1963) S01E01.mkv | Downloads/Doctor Who (2005) S01E01.mkv", "Doctor Who [-] > 1 [-] > 1 | Doctor Who [-] > 1 [-] > 1")]
    [InlineData("Doctor Who/Doctor Who (1963) S01E01.mkv | Doctor Who/Doctor Who (2005) S01E01.mkv", "Doctor Who [Doctor Who] > 1 [-] > 1 | Doctor Who [Doctor Who] > 1 [-] > 1")]
    [InlineData("Downloads/Doctor Who (2005) S01E01 - 1080p.mkv | Downloads/Doctor Who (2005) S01E01 - 720p.mkv", "Doctor Who [-] > 1 [-] > 1")]
    [InlineData("Downloads/Doctor Who (2005) S01E01 - 1080p.mkv | Downloads/Doctor Who S01E01 - 720p.mkv", "Doctor Who [-] > 1 [-] > 1")]
    [InlineData("Seven (1995)/Seven (1995) - 16x9.mkv | Seven (1995)/Seven (1995).mkv", "Movie Seven (1995)/Seven (1995).mkv")]
    public async Task EveryVideoInAFolder_IsStored(string files, string expected)
    {
        var paths = files.Split(" | ");
        await using var host = await CreateAsync(paths);

        await host.ScanAsync();

        Assert.Equal(
            paths.Where(p => p.EndsWith(".mkv", StringComparison.Ordinal)).Append(Movie).Select(host.GetPath).Order(StringComparer.Ordinal),
            host.GetItems().OfType<Video>().Select(v => v.Path).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Split(" | "), Describe(host));

        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Equal(expected.Split(" | "), Describe(host));
    }

    // The versions, parts and extras of a movie are named like it, so they are no more episodes than the movie itself.
    [Theory]
    [InlineData("8x10 (2009)/8x10 (2009) - 1080p.mkv", "8x10 (2009)/8x10 (2009).mkv")]
    [InlineData("8x10 (2009)/8x10 (2009) - 1080p.mkv", "8x10 (2009)/8x10 (2009).mkv", "8x10 (2009)/Stills/1.txt")]
    [InlineData("8x10 (2009)/8x10 (2009) - 1080p.mkv", "8x10 (2009)/8x10 (2009) - 720p.mkv")]
    [InlineData("8x10 (2009)/8x10 (2009)-cd1.mkv", "8x10 (2009)/8x10 (2009)-cd2.mkv")]
    [InlineData("8x10 (2009)/8x10 (2009)-trailer.mkv", "8x10 (2009)/8x10 (2009).mkv")]
    public async Task VersionsOfAMovieNamedLikeAnEpisode_AreOneMovie(params string[] files)
    {
        await using var host = await CreateAsync(files);

        await host.ScanAsync();

        Assert.Equal(files.Take(2).Append(Movie).Select(host.GetPath).Order(StringComparer.Ordinal), host.GetItems().OfType<Video>().Select(v => v.Path).Order(StringComparer.Ordinal));
        Assert.StartsWith("Movie 8x10 (2009)/8x10 (2009)", Assert.Single(Describe(host)), StringComparison.Ordinal);
    }

    // Unlike versions, other episodes do tell.
    [Fact]
    public async Task MovieNamedLikeAnEpisode_IsOneNextToOtherEpisodes()
    {
        await using var host = await CreateAsync("Downloads/Firefly 1x01.mkv", "Downloads/Firefly 1x02 - 1080p.mkv", "Downloads/Firefly 1x02 - 720p.mkv", "Downloads/Serenity (2005).mkv");

        await host.ScanAsync();

        Assert.Equal(["Firefly [-] > 1 [-] > 1", "Firefly [-] > 1 [-] > 2", "Movie Downloads/Serenity (2005).mkv"], Describe(host));
    }

    [Theory]
    [InlineData(EpisodeNfo, "Firefly [Firefly] > 1 [-] > 1 | Firefly [Firefly] > 1 [-] > 2")]
    [InlineData("<movie><title>Firefly</title></movie>", "Firefly [-] > 1 [-] > 2 | Movie Firefly/Serenity.mkv")]
    public async Task EpisodeOutsideOfItsSeriesFolder_JoinsAnEpisodeThatOnlyItsNfoTells(string content, string expected)
    {
        await using var host = await CreateAsync("Firefly/Serenity.mkv", "Firefly S01E02.mkv");
        host.AddText("Firefly/Serenity.nfo", content);

        await host.ScanAsync();

        Assert.Equal(expected.Split(" | "), Describe(host));
    }

    // An episode next to the folder of its series belongs there. The folder of a movie with that name is something else: the series would
    // have its images and its year, and would be deleted together with it.
    [Theory]
    [InlineData("Fargo (1996)/Fargo (1996).mkv | Fargo S01E01.mkv", "Fargo [-] > 1 [-] > 1 | Movie Fargo (1996)/Fargo (1996).mkv")]
    [InlineData("Fargo (1996)/Fargo (1996).mkv | Fargo (1996)/Fargo (1996) - 4K.mkv | Downloads/Fargo S01E01.mkv | Downloads/Lost S01E01.mkv", "Fargo [-] > 1 [-] > 1 | Lost [-] > 1 [-] > 1 | Movie Fargo (1996)/Fargo (1996).mkv")]
    [InlineData("Fargo (1996)/Fargo (1996).mkv | Fargo S01E01/Fargo S01E01.mkv", "Fargo [-] > 1 [-] > 1 | Movie Fargo (1996)/Fargo (1996).mkv")]
    [InlineData("Fargo (1996)/Fargo (1996).mkv | Fargo (2014)/Season 2/Fargo S02E01.mkv | Fargo S01E01.mkv", "Fargo [Fargo (2014)] > 1 [-] > 1 | Fargo [Fargo (2014)] > 2 [Fargo (2014)/Season 2] > 1 | Movie Fargo (1996)/Fargo (1996).mkv")]
    [InlineData("Fargo/Season 2/Fargo S02E01.mkv | Fargo S01E01.mkv", "Fargo [Fargo] > 1 [-] > 1 | Fargo [Fargo] > 2 [Fargo/Season 2] > 1")]
    [InlineData("Fargo/Season 1/Fargo S01E02.mkv | Fargo S01E01.mkv", "Fargo [Fargo] > 1 [Fargo/Season 1] > 1 | Fargo [Fargo] > 1 [Fargo/Season 1] > 2")]
    [InlineData("Fargo/Fargo S01E02.mkv | Fargo S01E01.mkv", "Fargo [Fargo] > 1 [-] > 1 | Fargo [Fargo] > 1 [-] > 2")]
    [InlineData("Fargo/Fargo S01E02/Fargo S01E02.mkv | Fargo S01E01.mkv", "Fargo [Fargo] > 1 [-] > 1 | Fargo [Fargo] > 1 [-] > 2")]
    public async Task EpisodeOutsideOfItsSeriesFolder_OnlyJoinsAFolderWithEpisodes(string files, string expected)
    {
        await using var host = await CreateAsync(files.Split(" | "));

        await host.ScanAsync();

        Assert.Equal(expected.Split(" | "), Describe(host));
        Assert.All(host.GetItems().OfType<Series>().Where(s => s.Path is null), s => Assert.Null(s.ProductionYear));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Equal(expected.Split(" | "), Describe(host));
    }

    [Theory]
    [InlineData("Firefly", "Firefly")]
    [InlineData("Downloads", "-")]
    public async Task NextEpisode_JoinsTheFirst(string folder, string seriesFolder)
    {
        await using var host = await CreateAsync($"{folder}/Firefly S01E01.mkv");
        await host.ScanAsync();

        host.AddFile($"{folder}/Firefly S01E02.mkv");
        await host.ScanAsync();

        Assert.Equal([$"Firefly [{seriesFolder}] > 1 [-] > 1", $"Firefly [{seriesFolder}] > 1 [-] > 2"], Describe(host));
        Assert.Single(host.GetItems().OfType<Series>());
        Assert.Single(host.GetItems().OfType<Season>());
    }

    // In a TV library there is no doubt that it is an episode, but the series has no folder there either.
    [Fact]
    public async Task EpisodeWithoutAFolderInATvLibrary_BelongsToItsSeries()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Tv", CollectionType.tvshows, "Firefly S01E01.mkv"));

        await host.ScanAsync();

        var series = Assert.Single(host.GetItems().OfType<Series>());
        var episode = host.GetItem<Episode>("Firefly S01E01.mkv");
        Assert.Equal((series.Id, series.PresentationUniqueKey), (episode.SeriesId, episode.SeriesPresentationUniqueKey));

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [episode.Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        episode = host.GetItem<Episode>("Firefly S01E01.mkv");
        Assert.Equal((series.Id, series.Name, series.PresentationUniqueKey), (episode.SeriesId, episode.SeriesName, episode.SeriesPresentationUniqueKey));
    }

    [Fact]
    public async Task LayoutOfTheDocumentation_IsIdentified()
    {
        const string A = "Series Name A (2010)";
        const string B = "Series Name B (2018)";
        await using var host = await CreateAsync(
            $"{A}/Season 00/Some Special.mkv",
            $"{A}/Season 00/Series Name A S00E01.mkv",
            $"{A}/Season 01/Series Name A S01E01-E02.mkv",
            $"{A}/Season 01/Series Name A S01E03.mkv",
            $"{A}/Season 02/Series Name A S02E03 Part 1.mkv",
            $"{A}/Season 02/Series Name A S02E03 Part 2.mkv",
            $"{B}/Season 01/Series Name B S01E01.mkv",
            $"{B}/Season 02/Series Name B S02E01-E02.mkv");

        await host.ScanAsync();

        Assert.Equal(
            [
                $"Series Name A [{A}] > 0 [{A}/Season 00] > ",
                $"Series Name A [{A}] > 0 [{A}/Season 00] > 1",
                $"Series Name A [{A}] > 1 [{A}/Season 01] > 1-2",
                $"Series Name A [{A}] > 1 [{A}/Season 01] > 3",
                $"Series Name A [{A}] > 2 [{A}/Season 02] > 3",
                $"Series Name B [{B}] > 1 [{B}/Season 01] > 1",
                $"Series Name B [{B}] > 2 [{B}/Season 02] > 1-2"
            ],
            Describe(host));
        Assert.Empty(_searches);
    }

    // The movies and episodes, except for the movie that is in every library here. Versions, parts and extras are left out.
    private static IReadOnlyList<string> Describe(PersistenceHost host)
    {
        var items = host.GetItems();
        Assert.IsType<Movie>(Assert.Single(items, i => i.Path == host.GetPath(Movie)));
        return items
            .OfType<Video>()
            .Where(v => v.OwnerId.Equals(Guid.Empty) && v.PrimaryVersionId is null && v.Path != host.GetPath(Movie))
            .Select(v => v is Episode episode ? DescribeEpisode(episode) : $"{v.GetType().Name} {GetPath(v)}")
            .Order(StringComparer.Ordinal)
            .ToList();

        string DescribeEpisode(Episode episode)
        {
            var series = items.OfType<Series>().SingleOrDefault(s => s.Id.Equals(episode.SeriesId));
            var season = items.OfType<Season>().SingleOrDefault(s => s.Id.Equals(episode.SeasonId));
            if (series is null || season is null)
            {
                return $"Episode {GetPath(episode)} without a {(series is null ? "series" : "season")}";
            }

            Assert.Equal((series.Id, series.Id), (season.SeriesId, season.ParentId));

            // This is how a series finds its episodes.
            Assert.Equal(series.PresentationUniqueKey, episode.SeriesPresentationUniqueKey);
            var last = episode.IndexNumberEnd is { } end ? $"-{end}" : string.Empty;
            return $"{series.Name} [{GetPath(series)}] > {season.IndexNumber} [{GetPath(season)}] > {episode.IndexNumber}{last}";
        }

        string GetPath(BaseItem item)
            => string.IsNullOrEmpty(item.Path) ? "-" : Path.GetRelativePath(host.Library.RootPath, item.Path).Replace(Path.DirectorySeparatorChar, '/');
    }

    private async Task AssertEpisodeAsync(string expected, string[] files, params (string Path, string Content)[] metadata)
    {
        await using var host = await CreateAsync(files);
        foreach (var (path, content) in metadata)
        {
            host.AddText(path, content);
        }

        await host.ScanAsync();

        Assert.Equal([expected], Describe(host));
        Assert.Empty(_searches);
    }

    private Task<PersistenceHost> CreateAsync(params string[] files)
        => PersistenceHost.CreateAsync(new FixtureLibrary("Mixed", null, string.Join('\n', [Movie, .. files])), s =>
        {
            s.AddSingleton<IMetadataProvider>(new OnlineProvider<Movie, MovieInfo>(_searches));
            s.AddSingleton<IMetadataProvider>(new OnlineProvider<Series, SeriesInfo>(_searches));
        });

    /// <summary>
    /// Knows nothing, but remembers what it was asked to identify.
    /// </summary>
    private sealed class OnlineProvider<T, TLookup>(ConcurrentQueue<string> searches) : IRemoteMetadataProvider<T, TLookup>
        where T : BaseItem, IHasLookupInfo<TLookup>, new()
        where TLookup : ItemLookupInfo, new()
    {
        public string Name => "Online " + typeof(T).Name;

        public Task<MetadataResult<T>> GetMetadata(TLookup info, CancellationToken cancellationToken) => Task.FromResult(new MetadataResult<T>());

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(TLookup searchInfo, CancellationToken cancellationToken)
        {
            searches.Enqueue($"{typeof(T).Name}: {searchInfo.Name}");
            return Task.FromResult(Enumerable.Empty<RemoteSearchResult>());
        }

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
