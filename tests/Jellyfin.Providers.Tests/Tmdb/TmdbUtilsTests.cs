using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Plugins.Tmdb;
using TMDbLib.Objects.Search;
using Xunit;

namespace Jellyfin.Providers.Tests.Tmdb
{
    public static class TmdbUtilsTests
    {
        [Theory]
        [InlineData("de", "de")]
        [InlineData("En", "En")]
        [InlineData("de-de", "de-DE")]
        [InlineData("en-US", "en-US")]
        [InlineData("de-CH", "de")]
        public static void NormalizeLanguage_Valid_Success(string input, string expected)
        {
            Assert.Equal(expected, TmdbUtils.NormalizeLanguage(input));
        }

        [Theory]
        [InlineData("es-419", null, "es,null,en")]
        [InlineData("es-419", "MX", "es-MX,null,en")]
        [InlineData("pt-BR", null, "pt-BR,null,en")]
        [InlineData("en", null, "en,null")]
        [InlineData("", null, "null,en")]
        public static void GetImageLanguagesParam_Valid_Success(string language, string? countryCode, string expected)
        {
            Assert.Equal(expected, TmdbUtils.GetImageLanguagesParam(language, countryCode));
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("", "")]
        public static void NormalizeLanguage_Invalid_Equal(string? input, string? expected)
        {
            Assert.Equal(expected, TmdbUtils.NormalizeLanguage(input!));
        }

        [Theory]
        // A regional request is only answered with a region when the image contradicts it.
        [InlineData("pt", "BR", "pt-BR", "pt-BR")]
        [InlineData("pt", "PT", "pt-BR", "pt-PT")]
        [InlineData("en", "GB", "en-US", "en-GB")]
        [InlineData("en", "US", "en-US", "en-US")]
        [InlineData("en", null, "en-US", "en-US")]
        // Regions TMDb does not have match the images it files under the countries they cover.
        [InlineData("es", "MX", "es-419", "es-419")]
        [InlineData("es", "AR", "es-419", "es-419")]
        [InlineData("es", "ES", "es-419", "es-ES")]
        [InlineData("de", "DE", "de-CH", "de-CH")]
        // TMDb files nearly every image under a region, which must not stop a plain request matching.
        [InlineData("en", "US", "en", "en")]
        [InlineData("pt", "PT", "pt", "pt")]
        // An image in another language keeps its bare code, so the English fallback still resolves.
        [InlineData("en", "US", "pt-BR", "en")]
        [InlineData("de", "DE", "en-US", "de")]
        // TMDb returns xx rather than an empty string for an image with no text.
        [InlineData("xx", "US", "en-US", "")]
        [InlineData("", "US", "en-US", "")]
        [InlineData(null, null, "en-US", "")]
        public static void GetImageLanguage_Valid_Success(string? imageLanguage, string? imageRegion, string? requestLanguage, string expected)
        {
            Assert.Equal(expected, TmdbUtils.GetImageLanguage(imageLanguage, imageRegion, requestLanguage));
        }

        [Theory]
        [InlineData("11", true, 11)]
        // An id another provider filed under the TMDb key must not throw, it is simply not a TMDb id.
        [InlineData("nm0000123", false, 0)]
        [InlineData("tt0113375", false, 0)]
        [InlineData("11.0", false, 0)]
        [InlineData("-11", false, 0)]
        [InlineData("0", false, 0)]
        [InlineData("", false, 0)]
        [InlineData(null, false, 0)]
        public static void TryParseTmdbId_OnlyAcceptsTmdbIds(string? value, bool expected, int expectedId)
        {
            Assert.Equal(expected, TmdbUtils.TryParseTmdbId(value, out var tmdbId));
            Assert.Equal(expectedId, tmdbId);
        }

        [Theory]
        [InlineData("11", true, 11)]
        [InlineData("nm0000123", false, 0)]
        public static void TryGetTmdbId_OnlyAcceptsTmdbIds(string value, bool expected, int expectedId)
        {
            var item = new Movie();
            item.ProviderIds[MetadataProvider.Tmdb.ToString()] = value;

            Assert.Equal(expected, item.TryGetTmdbId(out var tmdbId));
            Assert.Equal(expectedId, tmdbId);
        }

        [Fact]
        public static void TryGetTmdbId_NoId_False()
        {
            Assert.False(new Movie().TryGetTmdbId(out var tmdbId));
            Assert.Equal(0, tmdbId);
        }

        [Theory]
        [InlineData("The Amityville Horror", "The Amityville Horror")]
        [InlineData("WALL-E", "WALL E")]
        // The interpunct is kept, it matches the TMDb title better than a space does.
        [InlineData("WALL·E", "WALL·E")]
        [InlineData("50-50", "50 50")]
        [InlineData("A Christmas No. 1", "A Christmas No 1")]
        // Vulgar fractions are numbers, dropping them turned "8½" into a search for "8".
        [InlineData("8½", "8½")]
        [InlineData("9½ Weeks", "9½ Weeks")]
        [InlineData("  Léon: The Professional  ", "Léon The Professional")]
        // A lookup result may omit its name; cleaning must not throw.
        [InlineData(null, "")]
        [InlineData("", "")]
        public static void CleanName_Valid_Success(string? name, string expected)
        {
            Assert.Equal(expected, TmdbUtils.CleanName(name));
        }

        [Theory]
        [InlineData("WALL-E", "wall e")]
        [InlineData("WALL·E", "wall e")]
        [InlineData("WALL E", "wall e")]
        [InlineData("8½", "8½")]
        [InlineData("Ocean's Eleven", "ocean s eleven")]
        // Titles that merely hold the same letters keep the form they had before the umlauts fold.
        [InlineData("Queen", "queen")]
        [InlineData("Michael", "michael")]
        [InlineData("Mission Impossible", "mission impossible")]
        // German umlauts are spelled as digraphs in file names, so both spellings fold to the same form.
        [InlineData("Die Brücke", "die bruecke")]
        [InlineData("Die Bruecke", "die bruecke")]
        [InlineData("Die Straße", "die strasse")]
        [InlineData(null, "")]
        [InlineData("   ", "")]
        public static void NormalizeTitle_Valid_Success(string? title, string expected)
        {
            Assert.Equal(expected, TmdbUtils.NormalizeTitle(title));
        }

        [Theory]
        [InlineData("Die Bruecke", "Die Brücke")]
        [InlineData("Das Boese", "Das Böse")]
        // Every digraph is replaced at once, so one lookup costs one extra search request.
        [InlineData("Der Baer und die Buehne", "Der Bär und die Bühne")]
        [InlineData("BRUECKE", "BRÜCKE")]
        // The eszett is not respelled: TMDb folds it on its own and "ss" is far too common.
        [InlineData("Die Strasse", null)]
        [InlineData("STRASSE", null)]
        // An ordinary word holding the same letters is respelled as well; the spelling is only
        // searched when the name itself found nothing.
        [InlineData("Michael", "Michäl")]
        // A name spelled with umlauts has no digraph to replace.
        [InlineData("Die Brücke", null)]
        [InlineData("Mulan", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public static void GetUmlautSearchName_Valid_Success(string? name, string? expected)
        {
            Assert.Equal(expected, TmdbUtils.GetUmlautSearchName(name));
        }

        [Fact]
        public static async Task SearchWithUmlautFallbackAsync_SearchesOnceAndKeepsTheMatch()
        {
            var searched = new List<string>();
            Task<IReadOnlyList<SearchMovie>?> Search(string name)
            {
                searched.Add(name);
                IReadOnlyList<SearchMovie> results = name == "Der Bär und die Bühne" ? [Movie(9, "Der Bär und die Bühne", "Der Bär und die Bühne", 1990)] : [];
                return Task.FromResult<IReadOnlyList<SearchMovie>?>(results);
            }

            var results = await TmdbUtils.SearchWithUmlautFallbackAsync(
                Array.Empty<SearchMovie>(),
                "Der Baer und die Buehne",
                "Der Baer und die Buehne",
                Search,
                TmdbUtils.HasTitleMatch);

            Assert.Equal(["Der Bär und die Bühne"], searched);
            Assert.Equal(9, Assert.Single(results!).Id);
        }

        [Fact]
        public static async Task SearchWithUmlautFallbackAsync_KeepsResultsWithTheName()
        {
            var searched = 0;
            Task<IReadOnlyList<SearchMovie>?> Search(string name)
            {
                searched++;
                return Task.FromResult<IReadOnlyList<SearchMovie>?>([]);
            }

            IReadOnlyList<SearchMovie> results = [Movie(7, "Michael", "Michael", 1996)];
            var returned = await TmdbUtils.SearchWithUmlautFallbackAsync(
                results,
                "Michael",
                "Michael",
                Search,
                TmdbUtils.HasTitleMatch);

            Assert.Equal(0, searched);
            Assert.Same(results, returned);
        }

        [Fact]
        public static async Task SearchWithUmlautFallbackAsync_SkipsNamesWithoutDigraph()
        {
            var searched = 0;
            Task<IReadOnlyList<SearchMovie>?> Search(string name)
            {
                searched++;
                return Task.FromResult<IReadOnlyList<SearchMovie>?>([]);
            }

            var returned = await TmdbUtils.SearchWithUmlautFallbackAsync(
                Array.Empty<SearchMovie>(),
                "Mulan",
                "Mulan",
                Search,
                TmdbUtils.HasTitleMatch);

            Assert.Equal(0, searched);
            Assert.Empty(returned!);
        }

        [Theory]
        // An unconfigured size fetches the original image, so it keeps the original resolution.
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("original", true)]
        [InlineData("Original", true)]
        [InlineData("w500", false)]
        [InlineData("original2", false)]
        public static void IsOriginalImageSize_Valid_Success(string? size, bool expected)
        {
            Assert.Equal(expected, TmdbUtils.IsOriginalImageSize(size));
        }

        [Theory]
        [MemberData(nameof(FindBestMatch_Movies_TestData))]
        public static void FindBestMatch_Movies_PicksExpected(string description, string name, int year, IReadOnlyList<SearchMovie> results, int expectedId)
        {
            var match = TmdbUtils.FindBestMatch(results, name, year);

            Assert.NotNull(match);
            Assert.True(expectedId == match.Id, $"{description}: expected {expectedId} but matched {match.Id}");
        }

        [Fact]
        public static void FindBestMatch_Series_PicksMatchingFirstAirYear()
        {
            IReadOnlyList<SearchTv> results =
            [
                Series(10042, "Doc", "Doc", 2001),
                Series(101048, "Doc", "Doc", 2020),
                Series(255055, "Doc", "Doc", 2025),
                Series(2430, "Doc Martin", "Doc Martin", 2004)
            ];

            var match = TmdbUtils.FindBestMatch(results, "Doc", 2025);

            Assert.NotNull(match);
            Assert.Equal(255055, match.Id);
        }

        [Fact]
        public static void FindBestMatch_NoResults_ReturnsNull()
        {
            Assert.Null(TmdbUtils.FindBestMatch(Array.Empty<SearchMovie>(), "Mulan", 2020));
            Assert.Null(TmdbUtils.FindBestMatch(Array.Empty<SearchTv>(), "Doc", 2025));
            Assert.Null(TmdbUtils.FindBestMatch((IReadOnlyList<SearchMovie>?)null, "Mulan", 2020));
            Assert.Null(TmdbUtils.FindBestMatch((IReadOnlyList<SearchTv>?)null, "Doc", 2025));
        }

        [Fact]
        public static void HasTitleMatch_Movies_MatchesDigraphSpellingOfUmlaut()
        {
            IReadOnlyList<SearchMovie> results = [Movie(1566, "Die Brücke", "Die Brücke", 1959), Movie(1, "The Bridge", "The Bridge", 1959)];

            Assert.True(TmdbUtils.HasTitleMatch(results, "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch([Movie(1, "The Bridge", "The Bridge", 1959)], "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch(Array.Empty<SearchMovie>(), "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch((IReadOnlyList<SearchMovie>?)null, "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch(results, null));
            Assert.False(TmdbUtils.HasTitleMatch(results, "  "));
        }

        [Fact]
        public static void HasTitleMatch_Movies_MatchesEszettSpelling()
        {
            Assert.True(TmdbUtils.HasTitleMatch([Movie(2, "Die Straße", "Die Straße", 1959)], "Die Strasse"));
        }

        [Fact]
        public static void HasTitleMatch_Series_MatchesOriginalName()
        {
            Assert.True(TmdbUtils.HasTitleMatch([Series(100, "The Bridge", "Die Brücke", 1959)], "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch([Series(101, "Doc", "Doc", 2001)], "Die Bruecke"));
            Assert.False(TmdbUtils.HasTitleMatch((IReadOnlyList<SearchTv>?)null, "Die Bruecke"));
        }

        public static TheoryData<string, string, int, IReadOnlyList<SearchMovie>, int> FindBestMatch_Movies_TestData()
            => new()
            {
                // TMDb's year parameter does not filter, so the remake and the original both come back and
                // the wrong one is first. Results are in the order the live API returned them.
                {
                    "Mulan (2020)", "Mulan", 2020,
                    [Movie(10674, "Mulan", "Mulan", 1998), Movie(337401, "Mulan", "Mulan", 2020), Movie(752662, "Hua Mulan", "花木兰", 2020)],
                    337401
                },
                {
                    "Mulan (1998)", "Mulan", 1998,
                    [Movie(10674, "Mulan", "Mulan", 1998), Movie(337401, "Mulan", "Mulan", 2020), Movie(752662, "Hua Mulan", "花木兰", 2020)],
                    10674
                },
                {
                    "Aladdin (2019)", "Aladdin", 2019,
                    [Movie(812, "Aladdin", "Aladdin", 1992), Movie(420817, "Aladdin", "Aladdin", 2019), Movie(602411, "Adventures of Aladdin", "Adventures of Aladdin", 2019)],
                    420817
                },
                {
                    "The Lion King (2019)", "The Lion King", 2019,
                    [Movie(8587, "The Lion King", "The Lion King", 1994), Movie(420818, "The Lion King", "The Lion King", 2019)],
                    420818
                },
                {
                    "The Amityville Horror (1979)", "The Amityville Horror", 1979,
                    [Movie(10065, "The Amityville Horror", "The Amityville Horror", 2005), Movie(11449, "The Amityville Horror", "The Amityville Horror", 1979)],
                    11449
                },
                // A featurette outranks the film it belongs to. The interpunct must not stop "WALL-E" from
                // matching "WALL·E", or the prefix match on the featurette wins.
                {
                    "WALL-E (2008)", "WALL-E", 2008,
                    [Movie(877268, "WALL·E's Treasures & Trinkets", "WALL·E's Treasures & Trinkets", 2008), Movie(10681, "WALL·E", "WALL·E", 2008), Movie(10673, "Wall Street", "Wall Street", 1987)],
                    10681
                },
                // The name only survives as "8" if the fraction is stripped, and then every 1963 result ties.
                {
                    "8½ (1963)", "8½", 1963,
                    [Movie(422801, "Interpol Code 8", "国際秘密警察　指令第８号", 1963), Movie(520251, "Um 8 Uhr kommt Sadowski", "Um 8 Uhr kommt Sadowski", 1963), Movie(422, "8½", "8½", 1963)],
                    422
                },
                // Matched on the original title, the localized one is unrecognizable.
                {
                    "Ściany mają uszy (1966)", "Ściany mają uszy", 1966,
                    [Movie(1, "Something Else", "Something Else", 1966), Movie(2, "Walls Have Ears", "Ściany mają uszy", 1966)],
                    2
                },
                // The name spells the umlaut as a digraph while TMDb indexes the title with the umlaut.
                // The matching title has to outrank the same-year result TMDb returned first.
                {
                    "Umlaut digraph in name", "Die Bruecke", 1959,
                    [Movie(1, "The Bridge", "The Bridge", 1959), Movie(1566, "Die Brücke", "Die Brücke", 1959)],
                    1566
                },
                // Regional release dates straddle the new year, so a year that is off by one still matches.
                {
                    "Off by one year", "Some Movie", 2011,
                    [Movie(1, "Some Movie", "Some Movie", 2015), Movie(2, "Some Movie", "Some Movie", 2010)],
                    2
                },
                // M. Night Shyamalan's Split premiered at a festival in 2016 and was released in 2017, so the obscure
                // 2016 film of the same name must not outrank it. Years one apart tie and TMDb's own ordering decides.
                {
                    "Split (2016)", "Split", 2016,
                    [Movie(381288, "Split", "Split", 2017), Movie(358364, "Split", "Split", 2016)],
                    381288
                },
                // Two years apart is a different film, so the tie only covers a year off by one.
                {
                    "Two years apart", "Some Movie", 2016,
                    [Movie(1, "Some Movie", "Some Movie", 2018), Movie(2, "Some Movie", "Some Movie", 2016)],
                    2
                },
                // Nothing matches the name, so TMDb's own ordering is kept.
                {
                    "A Christmas No. 1 (2021)", "A Christmas No. 1", 2021,
                    [Movie(878111, "A Christmas Number One", "A Christmas Number One", 2021), Movie(2, "Ten Hours for Christmas", "10 Horas para o Natal", 2021)],
                    878111
                },
                // A title that matches always beats one that only shares the year.
                {
                    "Title outranks year", "Some Movie", 2020,
                    [Movie(1, "A Different Movie", "A Different Movie", 2020), Movie(2, "Some Movie", "Some Movie", 1994)],
                    2
                },
                // Without a year the title alone decides, and equally good titles keep TMDb's order.
                {
                    "No year known", "Mulan", 0,
                    [Movie(10674, "Mulan", "Mulan", 1998), Movie(337401, "Mulan", "Mulan", 2020)],
                    10674
                },
                // An unparsable name must not throw or reorder anything.
                {
                    "Empty name", "  ", 2020,
                    [Movie(1, "Some Movie", "Some Movie", 1994), Movie(2, "Some Movie", "Some Movie", 2020)],
                    1
                }
            };

        private static SearchMovie Movie(int id, string title, string originalTitle, int year)
            => new()
            {
                Id = id,
                Title = title,
                OriginalTitle = originalTitle,
                ReleaseDate = new DateTime(year, 6, 1, 0, 0, 0, DateTimeKind.Utc)
            };

        private static SearchTv Series(int id, string name, string originalName, int year)
            => new()
            {
                Id = id,
                Name = name,
                OriginalName = originalName,
                FirstAirDate = new DateTime(year, 6, 1, 0, 0, 0, DateTimeKind.Utc)
            };
    }
}
