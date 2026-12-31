using System;
using System.Linq;
using Jellyfin.Api.Helpers;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public static class OfflineDownloadMetadataTests
{
    [Fact]
    public static void BuildMetadataTags_PopulatesMovieMetadata()
    {
        var movie = new Movie
        {
            Name = "Inception",
            PremiereDate = new DateTime(2010, 7, 16, 0, 0, 0, DateTimeKind.Utc),
            ProductionYear = 2010,
            Overview = "A thief who steals corporate secrets through dream-sharing technology.",
            Tagline = "Your mind is the scene of the crime.",
            Genres = ["Action", "Sci-Fi", "Thriller"],
            Studios = ["Warner Bros. Pictures", "Legendary Entertainment"]
        };

        var tags = OfflineDownloadMetadata.BuildMetadataTags(movie).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);

        Assert.Equal("Inception", tags["title"]);
        Assert.Equal("2010-07-16", tags["date"]);
        Assert.Equal("2010", tags["year"]);
        Assert.Equal("A thief who steals corporate secrets through dream-sharing technology.", tags["synopsis"]);
        Assert.Equal("Your mind is the scene of the crime.", tags["description"]);
        Assert.Equal("Action, Sci-Fi, Thriller", tags["genre"]);
        Assert.Equal("Warner Bros. Pictures", tags["network"]);
        Assert.Equal("9", tags["media_type"]);
        Assert.False(tags.ContainsKey("show"));
        Assert.False(tags.ContainsKey("episode_id"));
    }

    [Fact]
    public static void BuildMetadataTags_PopulatesEpisodeMetadata()
    {
        var episode = new Episode
        {
            Name = "Ozymandias",
            SeriesName = "Breaking Bad",
            ParentIndexNumber = 5,
            IndexNumber = 14,
            PremiereDate = new DateTime(2013, 9, 15, 0, 0, 0, DateTimeKind.Utc),
            ProductionYear = 2013,
            Overview = "Everyone copes with radically changed circumstances.",
            Genres = ["Crime", "Drama"],
            Studios = ["AMC"]
        };

        var tags = OfflineDownloadMetadata.BuildMetadataTags(episode).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);

        Assert.Equal("Ozymandias", tags["title"]);
        Assert.Equal("Breaking Bad", tags["show"]);
        Assert.Equal("5", tags["season_number"]);
        Assert.Equal("14", tags["episode_sort"]);
        Assert.Equal("S05E14", tags["episode_id"]);
        Assert.Equal("10", tags["media_type"]);
        Assert.Equal("2013-09-15", tags["date"]);
        Assert.Equal("2013", tags["year"]);
        Assert.Equal("Everyone copes with radically changed circumstances.", tags["synopsis"]);
        Assert.Equal("Everyone copes with radically changed circumstances.", tags["description"]);
        Assert.Equal("Crime, Drama", tags["genre"]);
        Assert.Equal("AMC", tags["network"]);
    }

    [Fact]
    public static void BuildMetadataTags_OmitsEmptyAndWhitespaceFields()
    {
        var movie = new Movie
        {
            Name = "Minimal",
            ProductionYear = 2025,
            Overview = "   \r\n\t  ",
            Tagline = string.Empty,
            Genres = [string.Empty, "  "],
            Studios = []
        };

        var tags = OfflineDownloadMetadata.BuildMetadataTags(movie).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);

        Assert.Equal("Minimal", tags["title"]);
        Assert.Equal("2025", tags["date"]);
        Assert.Equal("2025", tags["year"]);
        Assert.Equal("9", tags["media_type"]);
        Assert.False(tags.ContainsKey("synopsis"));
        Assert.False(tags.ContainsKey("description"));
        Assert.False(tags.ContainsKey("genre"));
        Assert.False(tags.ContainsKey("network"));
    }

    [Fact]
    public static void BuildFfmpegMetadataArguments_EscapesQuotesBackslashesAndControlCharacters()
    {
        var movie = new Movie
        {
            Name = "He said \"Hello\" \\ world\\",
            Overview = "Line 1\r\nLine 2\twith\0null"
        };

        var args = OfflineDownloadMetadata.BuildFfmpegMetadataArguments(movie);

        Assert.Contains("-metadata \"title=He said \\\"Hello\\\" \\ world\\\\\"", args, StringComparison.Ordinal);
        Assert.Contains("-metadata \"synopsis=Line 1 Line 2 withnull\"", args, StringComparison.Ordinal);
        Assert.Contains("-metadata \"description=Line 1 Line 2 withnull\"", args, StringComparison.Ordinal);
        Assert.Contains("-metadata \"media_type=9\"", args, StringComparison.Ordinal);
    }

    [Fact]
    public static void BuildMetadataTags_TruncatesLongSynopsis()
    {
        var movie = new Movie
        {
            Name = "Long Overview",
            Overview = new string('a', OfflineDownloadMetadata.MaxValueLength + 500)
        };

        var tags = OfflineDownloadMetadata.BuildMetadataTags(movie).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);

        Assert.Equal(OfflineDownloadMetadata.MaxValueLength, tags["synopsis"].Length);
        Assert.Equal(OfflineDownloadMetadata.MaxValueLength, tags["description"].Length);
    }

    [Fact]
    public static void BuildMetadataTags_ThrowsOnNullItem()
    {
        Assert.Throws<ArgumentNullException>(() => OfflineDownloadMetadata.BuildMetadataTags(null!));
        Assert.Throws<ArgumentNullException>(() => OfflineDownloadMetadata.BuildFfmpegMetadataArguments(null!));
    }
}
