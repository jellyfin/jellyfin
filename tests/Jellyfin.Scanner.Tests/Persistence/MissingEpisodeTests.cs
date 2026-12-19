using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Covers which placeholders of missing episodes go once there are files. That cannot be decided on episode numbers alone: aired,
/// DVD and absolute orders number the same episodes differently, so the tail of the longer order is the episodes the user owns
/// rather than the ones they lack.
/// </summary>
[Collection(ServerHostTests.Name)]
public class MissingEpisodeTests
{
    private const string E1 = "Show/Season 1/Show S01E01.mkv";
    private const string E2 = "Show/Season 1/Show S01E02.mkv";

    [Fact]
    public void IdOfAPresentEpisode_IsObsolete()
    {
        // The Six Million Dollar Man S3: 21 files numbered in DVD order, 23 episodes in aired order, so aired 22 and 23 are the
        // files stored as 20 and 21. The aired-only two-parter the user really does not have keeps its missing episodes.
        Episode[] present = [Create(20, (MetadataProvider.Tvdb, "236715")), Create(21, (MetadataProvider.Tvdb, "236716"))];

        Assert.Equal([22, 23], FindObsolete(
            [
                Create(15, (MetadataProvider.Tvdb, "4273533")),
                Create(22, (MetadataProvider.Tvdb, "236715")),
                Create(23, (MetadataProvider.Tvdb, "236716"))
            ],
            present));
    }

    [Fact]
    public void IdSharedBySeveralEpisodes_IsNotAnIdentity()
    {
        // A series' own IMDb ID lands on every episode, and TMDb reports an unknown TVRage ID as 0. Taking either for an episode
        // identity would let one file delete every missing episode of the series.
        Episode[] present =
        [
            Create(1, (MetadataProvider.Imdb, "tt0836592"), (MetadataProvider.TvRage, "0"), (MetadataProvider.Tvdb, "1001")),
            Create(2, (MetadataProvider.Imdb, "tt0836592"), (MetadataProvider.TvRage, "0"), (MetadataProvider.Tvdb, "1002"))
        ];

        Assert.Equal([5], FindObsolete(
            [
                Create(3, (MetadataProvider.Imdb, "tt0836592")),
                Create(4, (MetadataProvider.TvRage, "0")),
                Create(5, (MetadataProvider.Tvdb, "1001"))
            ],
            present));
    }

    [Fact]
    public void BlankId_IsIgnored()
    {
        // SetProviderId refuses these, but a row written by an older version can still hold one.
        var present = Create(1);
        present.ProviderIds["Tvdb"] = " ";
        var missing = Create(2);
        missing.ProviderIds["Tvdb"] = " ";

        Assert.Empty(FindObsolete([missing], [present]));
    }

    [Fact]
    public void Number_OnlyCountsInTheSameSeason()
    {
        var present = Create(2);
        present.IndexNumberEnd = 3;
        var special = Create(3);
        special.ParentIndexNumber = 0;

        Assert.Equal([3], FindObsolete([Create(1), Create(3), special, Create(4)], [present]));
        Assert.Equal([null], FindObsolete([new Episode { ParentIndexNumber = 3 }], [present]));
    }

    [Fact]
    public async Task NewFile_DeletesItsPlaceholder()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, E1));
        await host.ScanAsync();
        var season = host.GetItem<Season>("Show/Season 1");
        AddPlaceholder(host, season, 2);
        AddPlaceholder(host, season, 3);

        // Nothing changed, so nothing is missing less than before.
        await host.ScanAsync();
        Assert.Equal([2, 3], GetPlaceholders(host));

        host.AddFile(E2);
        await host.ScanAsync();
        Assert.Equal([3], GetPlaceholders(host));
        Assert.Equal(2, host.GetItem<Episode>(E2).IndexNumber);
    }

    private static IEnumerable<int?> FindObsolete(IEnumerable<Episode> missing, IReadOnlyCollection<Episode> present)
        => MissingEpisodeAggregator.FindObsolete(missing, present).Select(e => e.IndexNumber);

    private static Episode Create(int indexNumber, params (MetadataProvider Provider, string Id)[] providerIds)
    {
        var episode = new Episode { IndexNumber = indexNumber, ParentIndexNumber = 3 };
        foreach (var (provider, id) in providerIds)
        {
            episode.SetProviderId(provider, id);
        }

        return episode;
    }

    // As the plugin does it.
    private static void AddPlaceholder(PersistenceHost host, Season season, int number)
        => season.AddChild(new Episode
        {
            Id = Guid.NewGuid(),
            Name = "Episode " + number,
            IndexNumber = number,
            ParentIndexNumber = 1,
            IsVirtualItem = true,
            SeasonId = season.Id,
            SeriesId = season.SeriesId,
            SeriesName = season.SeriesName
        });

    private static IEnumerable<int?> GetPlaceholders(PersistenceHost host)
        => host.GetItems().OfType<Episode>().Where(e => e.IsVirtualItem).Select(e => e.IndexNumber).Order();
}
