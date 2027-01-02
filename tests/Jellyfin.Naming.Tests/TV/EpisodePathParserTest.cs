using System;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Xunit;

namespace Jellyfin.Naming.Tests.TV
{
    public class EpisodePathParserTest
    {
        // 20 quality tags, and 40 empty ones: both well within what a real release name carries.
        private const string Tags20 = "[1080p][HEVC][10bit][FLAC][Dual-Audio][BD][v2][REPACK][Multi-Subs][Uncensored]"
            + "[1080p][HEVC][10bit][FLAC][Dual-Audio][BD][v2][REPACK][Multi-Subs][Uncensored]";

        private const string EmptyTags40 = "[][][][][][][][][][][][][][][][][][][][]"
            + "[][][][][][][][][][][][][][][][][][][][]";

        private readonly NamingOptions _namingOptions = new NamingOptions();

        [Theory]
        [InlineData("/media/Foo/Foo-S01E01", true, "Foo", 1, 1)]
        [InlineData("/media/Foo - S04E011", true, "Foo", 4, 11)]
        [InlineData("/media/Foo/Foo s01x01", true, "Foo", 1, 1)]
        [InlineData("/media/Foo (2019)/Season 4/Foo (2019).S04E03", true, "Foo (2019)", 4, 3)]
        [InlineData(@"D:\media\Foo\Foo-S01E01", true, "Foo", 1, 1)]
        [InlineData(@"D:\media\Foo - S04E011", true, "Foo", 4, 11)]
        [InlineData(@"D:\media\Foo\Foo s01x01", true, "Foo", 1, 1)]
        [InlineData(@"D:\media\Foo (2019)\Season 4\Foo (2019).S04E03", true, "Foo (2019)", 4, 3)]
        [InlineData("/Season 2/Elementary - 02x03-04-15 - Ep Name.mp4", false, "Elementary", 2, 3)]
        [InlineData("/Season 1/seriesname S01E02 blah.avi", false, "seriesname", 1, 2)]
        [InlineData("/Running Man/Running Man S2017E368.mkv", false, "Running Man", 2017, 368)]
        [InlineData("/Season 1/seriesname 01x02 blah.avi", false, "seriesname", 1, 2)]
        [InlineData("/Season 25/The Simpsons.S25E09.Steal this episode.mp4", false, "The Simpsons", 25, 9)]
        [InlineData("/Season 1/seriesname S01x02 blah.avi", false, "seriesname", 1, 2)]
        [InlineData("/Season 2/Elementary - 02x03 - 02x04 - 02x15 - Ep Name.mp4", false, "Elementary", 2, 3)]
        [InlineData("/Season 1/seriesname S01xE02 blah.avi", false, "seriesname", 1, 2)]
        [InlineData("/Season 02/Elementary - 02x03 - x04 - x15 - Ep Name.mp4", false, "Elementary", 2, 3)]
        [InlineData("/Season 02/Elementary - 02x03x04x15 - Ep Name.mp4", false, "Elementary", 2, 3)]
        [InlineData("/Season 02/Elementary - 02x03-E15 - Ep Name.mp4", false, "Elementary", 2, 3)]
        [InlineData("/Season 1/Elementary - S01E23-E24-E26 - The Woman.mp4", false, "Elementary", 1, 23)]
        [InlineData("/The Wonder Years/The.Wonder.Years.S04.PDTV.x264-JCH/The Wonder Years s04e07 Christmas Party NTSC PDTV.avi", false, "The Wonder Years", 4, 7)]
        [InlineData("/The.Sopranos/Season 3/The Sopranos Season 3 Episode 09 - The Telltale Moozadell.avi", false, "The Sopranos", 3, 9)]
        [InlineData("/media/tv/Season 05, Episode 01 One.mkv", false, null, 5, 1)]
        [InlineData("/media/tv/Season 05, Episode 02 Two.mkv", false, null, 5, 2)]
        [InlineData("/Demo Show/Season 05/Season 05, Episode 01 One.mkv", false, "Demo Show", 5, 1)]
        [InlineData("/Demo Show/Season 05/Season 05, Episode 02 Two.mkv", false, "Demo Show", 5, 2)]
        [InlineData("/media/tv/Season 05 Episode 03 Three.mkv", false, null, 5, 3)]
        [InlineData("/media/tv/Season 01, Episode 10.mkv", false, null, 1, 10)]
        [InlineData("/media/tv/Season 12 Episode 05.mkv", false, null, 12, 5)]
        [InlineData("/Demo Show, Season 5, Episode 2.mkv", false, "Demo Show", 5, 2)]
        [InlineData("/Demo Show, Season 5, Episode 1.mkv", false, "Demo Show", 5, 1)]
        [InlineData("/Demo Show Season 5 Episode 2.mkv", false, "Demo Show", 5, 2)]
        [InlineData("/Demo, Show, Season 5, Episode 2.mkv", false, "Demo, Show", 5, 2)]
        // TODO: [InlineData("/Castle Rock 2x01 Que el rio siga su curso [WEB-DL HULU 1080p h264 Dual DD5.1 Subs].mkv", "Castle Rock", 2, 1)]
        // TODO: [InlineData("/After Life 1x06 Episodio 6 [WEB-DL NF 1080p h264 Dual DD 5.1 Sub].mkv", "After Life", 1, 6)]
        // TODO: [InlineData("/Season 4/Uchuu.Senkan.Yamato.2199.E03.avi", "Uchuu Senkan Yamoto 2199", 4, 3)]
        // TODO: [InlineData("The Daily Show/The Daily Show 25x22 - [WEBDL-720p][AAC 2.0][x264] Noah Baumbach-TBS.mkv", "The Daily Show", 25, 22)]
        // TODO: [InlineData("Watchmen (2019)/Watchmen 1x03 [WEBDL-720p][EAC3 5.1][h264][-TBS] - She Was Killed by Space Junk.mkv", "Watchmen (2019)", 1, 3)]
        // TODO: [InlineData("/The.Legend.of.Condor.Heroes.2017.V2.web-dl.1080p.h264.aac-hdctv/The.Legend.of.Condor.Heroes.2017.E07.V2.web-dl.1080p.h264.aac-hdctv.mkv", "The Legend of Condor Heroes 2017", 1, 7)]
        public void ParseEpisodesCorrectly(string path, bool isDirectory, string? name, int season, int episode)
        {
            EpisodePathParser p = new EpisodePathParser(_namingOptions);
            var res = p.Parse(path, isDirectory);

            Assert.True(res.Success);
            Assert.Equal(name, res.SeriesName);
            Assert.Equal(season, res.SeasonNumber);
            Assert.Equal(episode, res.EpisodeNumber);
        }

        [Theory]
        [InlineData("/test/01-03.avi", true, true)]
        public void EpisodePathParserTest_DifferentExpressionsParameters(string path, bool? isNamed, bool? isOptimistic)
        {
            EpisodePathParser p = new EpisodePathParser(_namingOptions);
            var res = p.Parse(path, false, isNamed, isOptimistic);

            Assert.True(res.Success);
        }

        [Fact]
        public void EpisodePathParserTest_FalsePositivePixelRate()
        {
            EpisodePathParser p = new EpisodePathParser(_namingOptions);
            var res = p.Parse("Series Special (1920x1080).mkv", false);

            Assert.False(res.Success);
        }

        [Fact]
        public void EpisodeResolverTest_WrongExtension()
        {
            var res = new EpisodeResolver(_namingOptions).Resolve("test.mp3", false);
            Assert.Null(res);
        }

        [Fact]
        public void EpisodeResolverTest_WrongExtensionStub()
        {
            var res = new EpisodeResolver(_namingOptions).Resolve("dvd.disc", false);
            Assert.NotNull(res);
            Assert.True(res!.IsStub);
        }

        /*
         * EpisodePathParser.cs:130 is currently unreachable, but the piece of code is useful and could be reached with addition of new EpisodeExpressions.
         * In order to preserve it but achieve 100% code coverage the test case below with made up expressions and filename is used.
         */
        [Fact]
        public void EpisodePathParserTest_EmptyDateParsers()
        {
            NamingOptions o = new NamingOptions()
            {
                EpisodeExpressions = new[] { new EpisodeExpression("(([0-9]{4})-([0-9]{2})-([0-9]{2}) [0-9]{2}:[0-9]{2}:[0-9]{2})", true) }
            };
            o.Compile();

            EpisodePathParser p = new EpisodePathParser(o);
            var res = p.Parse("ABC_2019_10_21 11:00:00", false);

            Assert.True(res.Success);
        }

        [Theory]
        [InlineData("/media/tv/[Group] Series Name " + Tags20 + ".mkv")]
        [InlineData("/media/tv/" + EmptyTags40 + ".mkv")]
        public async Task EpisodePathParserTest_NameWithManyBracketedTags_Terminates(string path)
        {
            // A run of bracketed tags used to be matched with \[.*?\], which let the run be split up in
            // exponentially many ways. Names like these then took longer to parse than the whole scan they
            // belong to, so parsing has to be asserted to finish rather than only to be correct.
            EpisodePathParser p = new EpisodePathParser(_namingOptions);

            Task parse = Task.Run(() => p.Parse(path, false));
            Task finished = await Task.WhenAny(
                parse,
                Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ConfigureAwait(true);

            Assert.Same(parse, finished);
        }
    }
}
