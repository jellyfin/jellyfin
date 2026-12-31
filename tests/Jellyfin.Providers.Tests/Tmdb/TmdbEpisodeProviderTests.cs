using MediaBrowser.Providers.Plugins.Tmdb.TV;
using TMDbLib.Objects.TvShows;
using Xunit;

namespace Jellyfin.Providers.Tests.Tmdb;

public class TmdbEpisodeProviderTests
{
    [Fact]
    public void MergeEpisodes_FreshAndSingle_JoinsOnceAndPreservesSourceAndSlash()
    {
        var first = new TvEpisode { Id = 1, Name = "Rising (1)", Overview = "Plot 1" };
        var second = new TvEpisode { Id = 2, Name = "Rising (2)", Overview = "Plot 2" };

        var merged = TmdbEpisodeProvider.MergeEpisodes([first, second]);
        Assert.Equal("Rising (1) / Rising (2)", merged.Name);
        Assert.Equal("Plot 1 / Plot 2", merged.Overview);
        Assert.Equal("Rising (1)", first.Name);
        Assert.Equal("Plot 1", first.Overview);

        var single = TmdbEpisodeProvider.MergeEpisodes([new TvEpisode { Id = 1, Name = "Yes / No / Yes" }]);
        Assert.Equal("Yes / No / Yes", single.Name);
    }

    [Theory]
    [InlineData("title-pt1 / title-pt2", "title-pt1 / title-pt2", "title-pt1 / title-pt2")]
    [InlineData("title-pt1 / title-pt2", "title-pt2", "title-pt1 / title-pt2")]
    [InlineData("title-pt1", "title-pt1 / title-pt2", "title-pt1 / title-pt2")]
    [InlineData("title-pt1 / title-pt2", "title-pt2 / title-pt3", "title-pt1 / title-pt2 / title-pt3")]
    [InlineData("Pilot", "Pilot", "Pilot")]
    [InlineData("The End (1) / The End (2)", "the end (2)", "The End (1) / The End (2)")]
    [InlineData("Face / Off", "Payback", "Face / Off / Payback")]
    [InlineData("Bye Bye Birdie", "Bye Bye Baby", "Bye Bye Birdie / Bye Bye Baby")]
    [InlineData(null, "Rising (2)", "Rising (2)")]
    [InlineData("Rising (1)", "   ", "Rising (1)")]
    [InlineData(null, null, null)]
    public void MergeEpisodes_MergesIdempotentlyWithoutDuplicating(string? first, string? second, string? expected)
    {
        var merged = TmdbEpisodeProvider.MergeEpisodes([new TvEpisode { Id = 1, Name = first, Overview = first }, new TvEpisode { Id = 2, Name = second, Overview = second }]);

        Assert.Equal(expected, merged.Name);
        Assert.Equal(expected, merged.Overview);
    }

    [Fact]
    public void MergeEpisodes_RepeatedMergeLoop_TitleLengthStaysConstant()
    {
        var current = TmdbEpisodeProvider.MergeEpisodes([new TvEpisode { Id = 1, Name = "title-pt1", Overview = "plot-pt1" }, new TvEpisode { Id = 2, Name = "title-pt2", Overview = "plot-pt2" }]);
        Assert.NotNull(current.Name);
        var expectedLength = current.Name.Length;

        for (var i = 0; i < 5; i++)
        {
            current = TmdbEpisodeProvider.MergeEpisodes([new TvEpisode { Id = 1, Name = current.Name, Overview = current.Overview }, new TvEpisode { Id = 2, Name = current.Name, Overview = current.Overview }]);

            Assert.NotNull(current.Name);
            Assert.Equal(expectedLength, current.Name.Length);
            Assert.Equal("title-pt1 / title-pt2", current.Name);
            Assert.Equal("plot-pt1 / plot-pt2", current.Overview);
        }
    }
}
