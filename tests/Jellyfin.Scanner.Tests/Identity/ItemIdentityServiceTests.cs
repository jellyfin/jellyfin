using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Identity.Providers;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identity;

public sealed class ItemIdentityServiceTests : IDisposable
{
    private readonly ErrorCollectingLoggerProvider _errors = new();
    private readonly LoggerFactory _loggers;

    public ItemIdentityServiceTests()
    {
        _loggers = new LoggerFactory([_errors]);
    }

    public void Dispose()
    {
        _loggers.Dispose();
        _errors.Dispose();
    }

    [Fact]
    public void Match_SameFileIsBetterThanSameMovie()
    {
        var sameMovie = CreateMovie("/old/A.mkv", 1, "tt1");
        var sameFile = CreateMovie("/old/Movie.mkv", 2);

        var match = Assert.Single(Match([CreateMovie("/new/Movie.mkv", 2, "tt1")], [sameMovie, sameFile]));

        Assert.Same(sameFile, match.Stored);
    }

    [Fact]
    public void Match_CertainMatchOfLaterItemWins()
    {
        var stored = CreateMovie("/old/Movie.mkv", 2, "tt1");
        var sameMovie = CreateMovie("/new/A.mkv", 1, "tt1");
        var sameFile = CreateMovie("/new/Movie.mkv", 2);

        var match = Assert.Single(Match([sameMovie, sameFile], [stored]));

        Assert.Same(sameFile, match.Found);
    }

    [Fact]
    public void Match_UsesEachItemOnce()
    {
        var found = new[] { CreateMovie("/new/1/Movie.mkv", 1), CreateMovie("/new/2/Movie.mkv", 1), CreateMovie("/new/3/Movie.mkv", 1) };
        var stored = new[] { CreateMovie("/old/2/Movie.mkv", 1), CreateMovie("/old/1/Movie.mkv", 1) };

        var matches = Match(found, stored);

        Assert.Equal([("/new/1/Movie.mkv", "/old/1/Movie.mkv"), ("/new/2/Movie.mkv", "/old/2/Movie.mkv")], matches.Select(m => (m.Found.Path, m.Stored.Path)));
    }

    [Fact]
    public void Match_DifferentTypes_AreNeverTheSame()
    {
        var movie = CreateMovie("/a/Movie.mkv", 1, "tt1");
        var trailer = CreateMovie("/a/Movie.mkv", 1);
        trailer.ExtraType = ExtraType.Trailer;
        var clip = CreateMovie("/a/Movie.mkv", 1);
        clip.ExtraType = ExtraType.Clip;
        var video = new Video { Path = "/a/Movie.mkv", Size = 1, Name = movie.Name };

        Assert.Empty(Match([movie], [trailer, clip, video]));
        Assert.Empty(Match([trailer], [clip]));
    }

    [Fact]
    public void Find_BestMatchComesFirst()
    {
        var samePath = CreateMovie("/z/Movie.mkv", 5);
        var sameFile = CreateMovie("/y/Movie.mkv", 1);
        var sameMovie = CreateMovie("/x/Other.mkv", 7, "tt1");
        var sameMovieToo = CreateMovie("/w/Other.mkv", 8, "tt1");
        var index = CreateService().CreateIndex(new[] { sameMovie, sameFile, samePath, sameMovieToo }, ItemIdentity.FromItem);

        var matches = index.Find(ItemIdentity.FromItem(CreateMovie("/z/Movie.mkv", 1, "tt1"))).ToList();

        Assert.Equal([samePath, sameFile, sameMovieToo, sameMovie], matches.Select(m => m.Item).Distinct(ReferenceEqualityComparer.Instance));
        Assert.Equal(matches.Order(), matches);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    [InlineData(null, null, false)]
    public void IsSameChild_ComparesSeasonsByNumber(int? a, int? b, bool expected)
    {
        Assert.Equal(expected, IsSameChild(new Season { IndexNumber = a, Path = "/a/Season" }, new Season { IndexNumber = b, Path = "/b/Season" }));
    }

    [Fact]
    public void IsSameChild_ComparesFoldersByName()
    {
        Assert.True(IsSameChild(new Folder { Path = "/a/Extras" }, new Folder { Path = "/b/Extras" }));
        Assert.False(IsSameChild(new Folder { Path = "/a/Extras" }, new Folder { Path = "/a/Other" }));
        Assert.False(IsSameChild(new Folder { Path = "/a/Extras" }, new Series { Path = "/b/Extras" }));
        Assert.False(IsSameChild(new Folder(), new Folder()));
    }

    [Fact]
    public void Providers_AreAskedInOrder()
    {
        var byPlugin = CreateMovie("/old/1.mkv", 1);
        var byName = CreateMovie("/old/Movie.mkv", 2);
        var found = CreateMovie("/new/Movie.mkv", 2);

        Assert.Same(byName, Assert.Single(Match([found], [byPlugin, byName], new PluginProvider(1000, i => i.Path == byName.Path ? [] : ["key"]))).Stored);
        Assert.Same(byPlugin, Assert.Single(Match([found], [byPlugin, byName], new PluginProvider(50, i => i.Path == byName.Path ? [] : ["key"]))).Stored);
    }

    [Fact]
    public void BrokenProvider_IsSkipped()
    {
        var stored = CreateMovie("/old/Movie.mkv", 1);

        // Fails only once the keys are read.
        var match = Assert.Single(Match([CreateMovie("/new/Movie.mkv", 1)], [stored], new PluginProvider(50, _ => new[] { 1, 0 }.Select(i => (1 / i).ToString(System.Globalization.CultureInfo.InvariantCulture)))));

        Assert.Same(stored, match.Stored);
        Assert.NotEmpty(_errors.Errors);
        Assert.All(_errors.Errors, e => Assert.Contains("Plugin", e, StringComparison.Ordinal));
    }

    private static Movie CreateMovie(string path, long size, string? imdbId = null)
    {
        var movie = new Movie { Path = path, Name = path, Size = size };
        if (imdbId is not null)
        {
            movie.SetProviderId(MetadataProvider.Imdb, imdbId);
        }

        return movie;
    }

    private bool IsSameChild(BaseItem a, BaseItem b) => CreateService().IsSameChild(ItemIdentity.FromItem(a), ItemIdentity.FromItem(b));

    private ItemIdentityService CreateService(params IItemIdentityProvider[] plugins)
        => new(
            [.. plugins, new FileDateIdentityProvider(), new TitleIdentityProvider(), new ProviderIdIdentityProvider(), new FileNameIdentityProvider(), new PathIdentityProvider()],
            _loggers.CreateLogger<ItemIdentityService>());

    private IReadOnlyList<(BaseItem Found, BaseItem Stored)> Match(IEnumerable<BaseItem> found, IEnumerable<BaseItem> stored, params IItemIdentityProvider[] plugins)
        => CreateService(plugins).Match(found, ItemIdentity.FromItem, stored, ItemIdentity.FromItem);

    private sealed class PluginProvider(int order, Func<ItemIdentity, IEnumerable<string>> getKeys) : IItemIdentityProvider
    {
        public string Name => "Plugin";

        public int Order => order;

        public IEnumerable<IdentityKey> GetKeys(ItemIdentity item) => getKeys(item).Select(k => IdentityKey.Create("Plugin", k));
    }
}
