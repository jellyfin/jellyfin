using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Providers.Plugins.MusicBrainz;
using MetaBrainz.Common;
using MetaBrainz.MusicBrainz.Interfaces.Entities;
using MetaBrainz.MusicBrainz.Interfaces.Searches;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Music;

public static class MusicBrainzQueryExtensionsTests
{
    [Fact]
    public static async Task RetryOnTransientErrorAsync_ServerBusy_RetriesAndSucceeds()
    {
        var attempts = 0;

        var result = await MusicBrainzQueryExtensions.RetryOnTransientErrorAsync(
            async _ =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);
                }

                return "found";
            },
            "test",
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Equal("found", result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public static async Task RetryOnTransientErrorAsync_ServerStaysBusy_GivesUp()
    {
        var attempts = 0;

        var error = await Assert.ThrowsAsync<HttpError>(() => MusicBrainzQueryExtensions.RetryOnTransientErrorAsync<string>(
            async _ =>
            {
                attempts++;
                throw await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);
            },
            "test",
            NullLogger.Instance,
            CancellationToken.None));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.Status);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public static async Task RetryOnTransientErrorAsync_NotFound_DoesNotRetry()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<HttpError>(() => MusicBrainzQueryExtensions.RetryOnTransientErrorAsync<string>(
            async _ =>
            {
                attempts++;
                throw await CreateErrorAsync(HttpStatusCode.NotFound, null);
            },
            "test",
            NullLogger.Instance,
            CancellationToken.None));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public static async Task GetRetryDelay_NoHint_BacksOffExponentially()
    {
        var error = await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, null);

        Assert.Equal(TimeSpan.FromSeconds(1), MusicBrainzQueryExtensions.GetRetryDelay(error, 1));
        Assert.Equal(TimeSpan.FromSeconds(2), MusicBrainzQueryExtensions.GetRetryDelay(error, 2));
    }

    [Fact]
    public static async Task GetRetryDelay_RetryAfterZero_WaitsMinimum()
    {
        var error = await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromSeconds(1), MusicBrainzQueryExtensions.GetRetryDelay(error, 1));
    }

    [Fact]
    public static async Task GetRetryDelay_RetryAfterLongerThanBackoff_UsesRetryAfter()
    {
        var error = await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(10));

        Assert.Equal(TimeSpan.FromSeconds(10), MusicBrainzQueryExtensions.GetRetryDelay(error, 1));
    }

    [Fact]
    public static async Task GetRetryDelay_LongRetryAfter_IsCapped()
    {
        var error = await CreateErrorAsync(HttpStatusCode.ServiceUnavailable, TimeSpan.FromHours(1));

        Assert.Equal(TimeSpan.FromSeconds(15), MusicBrainzQueryExtensions.GetRetryDelay(error, 1));
    }

    [Fact]
    public static async Task GetRetryDelay_RateLimitWindow_WaitsForReset()
    {
        var error = await CreateErrorAsync(
            HttpStatusCode.ServiceUnavailable,
            null,
            headers => headers.TryAddWithoutValidation("X-RateLimit-Reset", DateTimeOffset.UtcNow.AddSeconds(8).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));

        var delay = MusicBrainzQueryExtensions.GetRetryDelay(error, 1);

        Assert.InRange(delay, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(8));
    }

    [Fact]
    public static void SelectArtistByName_SimilarNameRankedFirst_PrefersExactName()
    {
        // Mirrors the MusicBrainz search for "Tron": Ladytron ranks first through its "Lady Tron" alias.
        var tronId = Guid.NewGuid();
        var results = new[]
        {
            CreateSearchResult("Ladytron", Guid.NewGuid(), "Lady Tron"),
            CreateSearchResult("Tron", tronId),
            CreateSearchResult("tron", Guid.NewGuid()),
        };

        var artist = MusicBrainzQueryExtensions.SelectArtistByName(results, "Tron");

        Assert.Equal(tronId, artist?.Id);
    }

    [Fact]
    public static void SelectArtistByName_ExactAliasRankedFirst_PrefersExactName()
    {
        var namedId = Guid.NewGuid();
        var results = new[]
        {
            CreateSearchResult("Ladytron", Guid.NewGuid(), "Tron"),
            CreateSearchResult("Tron", namedId),
        };

        var artist = MusicBrainzQueryExtensions.SelectArtistByName(results, "Tron");

        Assert.Equal(namedId, artist?.Id);
    }

    [Fact]
    public static void SelectArtistByName_NoExactName_UsesExactAlias()
    {
        var aliasedId = Guid.NewGuid();
        var results = new[]
        {
            CreateSearchResult("Other", Guid.NewGuid(), "Something else"),
            CreateSearchResult("Ladytron", aliasedId, "Tron"),
        };

        var artist = MusicBrainzQueryExtensions.SelectArtistByName(results, "Tron");

        Assert.Equal(aliasedId, artist?.Id);
    }

    [Fact]
    public static void SelectArtistByName_NoExactMatch_UsesFirstResult()
    {
        var firstId = Guid.NewGuid();
        var results = new[]
        {
            CreateSearchResult("Ladytron", firstId, "Lady Tron"),
            CreateSearchResult("Other", Guid.NewGuid()),
        };

        var artist = MusicBrainzQueryExtensions.SelectArtistByName(results, "Tron");

        Assert.Equal(firstId, artist?.Id);
    }

    [Theory]
    [InlineData("Tron", "Tron")]
    [InlineData("tron", "Tron")]
    [InlineData("TRON", "tron")]
    [InlineData("Beyonce", "Beyonc\u00e9")]
    public static void SelectArtistByName_NameDiffersInCaseOrDiacritics_Matches(string searchName, string artistName)
    {
        var matchId = Guid.NewGuid();
        var results = new[]
        {
            CreateSearchResult("Someone else", Guid.NewGuid()),
            CreateSearchResult(artistName, matchId),
        };

        var artist = MusicBrainzQueryExtensions.SelectArtistByName(results, searchName);

        Assert.Equal(matchId, artist?.Id);
    }

    [Fact]
    public static void SelectArtistByName_NoResults_ReturnsNull()
    {
        Assert.Null(MusicBrainzQueryExtensions.SelectArtistByName([], "Tron"));
    }

    private static ISearchResult<IArtist> CreateSearchResult(string name, Guid id, params string[] aliases)
    {
        var artist = new Mock<IArtist>();
        artist.SetupGet(a => a.Id).Returns(id);
        artist.SetupGet(a => a.Name).Returns(name);
        artist.SetupGet(a => a.Aliases).Returns(aliases.Select(CreateAlias).ToList());

        var searchResult = new Mock<ISearchResult<IArtist>>();
        searchResult.SetupGet(r => r.Item).Returns(artist.Object);

        return searchResult.Object;
    }

    private static IAlias CreateAlias(string name)
    {
        var alias = new Mock<IAlias>();
        alias.SetupGet(a => a.Name).Returns(name);

        return alias.Object;
    }

    private static async Task<HttpError> CreateErrorAsync(HttpStatusCode status, TimeSpan? retryAfter, Action<HttpResponseHeaders>? configureHeaders = null)
    {
        using var response = new HttpResponseMessage(status);
        if (retryAfter is not null)
        {
            response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter.Value);
        }

        configureHeaders?.Invoke(response.Headers);

        return await HttpError.FromResponseAsync(response);
    }
}
