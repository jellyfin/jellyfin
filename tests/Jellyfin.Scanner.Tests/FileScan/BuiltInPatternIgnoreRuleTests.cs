using Emby.Server.Implementations.Library;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.FileScan;

public class BuiltInPatternIgnoreRuleTests
{
    private readonly BuiltInPatternIgnoreRule _rule = new(Mock.Of<IServerApplicationPaths>(p => p.RootFolderPath == "/server/root"));

    [Theory]
    [InlineData("/media/small.jpg", true)]
    [InlineData("/media/big.jpg", false)]
    [InlineData("/media/albumart.jpg", true)]
    [InlineData("/media/movie.sample.mp4", true)]
    [InlineData("/media/movie/sample.mp4", true)]
    [InlineData("/media/movie/sample/movie.mp4", true)]
    [InlineData("/foo/sample/bar/baz.mkv", false)]
    [InlineData("/media/movies/the sample/the sample.mkv", false)]
    [InlineData("/media/movies/sampler.mkv", false)]
    [InlineData("/media/movies/minta.mkv", true)]
    [InlineData("/media/movies/#Recycle/test.txt", true)]
    [InlineData("/media/movies/#recycle/", true)]
    [InlineData("/media/movies/#recycle", true)]
    [InlineData("thumbs.db", true)]
    [InlineData(@"C:\media\movies\movie.avi", false)]
    [InlineData("/media/.hiddendir/file.mp4", false)]
    [InlineData("/media/.hiddendir", true)]
    [InlineData("/media/dir/.hiddenfile.mp4", true)]
    [InlineData("/media/dir/._macjunk.mp4", true)]
    [InlineData("/media/dir/movie.trickplay", true)]
    [InlineData("/volume1/video/Series/@eaDir", true)]
    [InlineData("/volume1/video/Series/@eaDir/file.txt", true)]
    [InlineData("/directory/@Recycle", true)]
    [InlineData("/directory/@Recycle/file.mp3", true)]
    [InlineData("/media/movies/.@__thumb", true)]
    [InlineData("/media/movies/.@__thumb/foo-bar-thumbnail.png", true)]
    [InlineData("/media/music/Foo B.A.R./epic.flac", false)]
    [InlineData("/media/music/Foo B.A.R", false)]
    [InlineData("/media/music/Foo B.A.R.", false)]
    [InlineData("/movies/.zfs/snapshot/AutoM-2023-09", true)]
    public void ShouldIgnore_MatchesLegacyPatterns(string path, bool expected)
    {
        Assert.Equal(expected, ShouldIgnore(path));
        Assert.Equal(expected, IgnorePatterns.ShouldIgnore(path));
    }

    [Theory]
    [InlineData("/server/root/small.jpg", false)]
    [InlineData("/server/root/extras", true)]
    public void ShouldIgnore_ServerFolder_IsNeverExcluded(string path, bool isDirectory)
        => Assert.False(ShouldIgnore(path, isDirectory));

    // The legacy rule excludes these because the legacy scanner looks for extras separately. Here they have to
    // reach identification, which links them to their owner.
    [Theory]
    [InlineData("/media/movies/Up/extras", true)]
    [InlineData("/media/movies/Up/trailers", true)]
    [InlineData("/media/movies/Up/theme.mp3", false)]
    public void ShouldIgnore_ExtrasAndThemeSongs_AreNotExcluded(string path, bool isDirectory)
        => Assert.False(ShouldIgnore(path, isDirectory));

    private bool ShouldIgnore(string path, bool isDirectory = false)
        => _rule.ShouldIgnore(
            ScanContextFactory.Entry(path, isDirectory),
            ScanContextFactory.Create(new InMemoryFileSystem(), "/media"));
}
