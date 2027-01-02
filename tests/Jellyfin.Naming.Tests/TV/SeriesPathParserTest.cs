using Emby.Naming.Common;
using Emby.Naming.TV;
using Xunit;

namespace Jellyfin.Naming.Tests.TV
{
    public class SeriesPathParserTest
    {
        private readonly NamingOptions _namingOptions = new NamingOptions();

        [Theory]
        [InlineData("The.Show.S01", "The.Show")]
        [InlineData("/The.Show.S01", "The.Show")]
        [InlineData("/some/place/The.Show.S01", "The.Show")]
        [InlineData("/something/The.Show.S01", "The.Show")]
        [InlineData("The Show Season 10", "The Show")]
        [InlineData("The Show S01E01", "The Show")]
        [InlineData("The Show S01E01 Episode", "The Show")]
        [InlineData("/something/The Show/Season 1", "The Show")]
        [InlineData("/something/The Show/S01", "The Show")]
        [InlineData("/Demo Show/Season 05/Season 05, Episode 2.mkv", "Demo Show")]
        [InlineData("/Demo Show, Season 5, Episode 2.mkv", "Demo Show")]
        [InlineData("/Demo Show, Season 5, Episode 1.mkv", "Demo Show")]
        [InlineData("/Demo Show Season 5 Episode 2.mkv", "Demo Show")]
        [InlineData("/Demo, Show, Season 5, Episode 2.mkv", "Demo, Show")]
        public void SeriesPathParserParseTest(string path, string name)
        {
            var res = SeriesPathParser.Parse(_namingOptions, path);

            Assert.Equal(name, res.SeriesName);
            Assert.True(res.Success);
        }

        [Theory]
        [InlineData("/media/Jujutsu Kaisen (BD_1280x720)")]
        [InlineData("/media/Show.1920x1080.BluRay")]
        public void SeriesPathParser_ResolutionPatternIsNotASeries(string path)
        {
            var res = SeriesPathParser.Parse(_namingOptions, path);

            Assert.False(res.Success);
        }
    }
}
