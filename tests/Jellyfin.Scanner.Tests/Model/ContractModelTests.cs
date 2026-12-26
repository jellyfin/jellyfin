using System;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Model;

public class ContractModelTests
{
    [Fact]
    public void ContainerKey_FromPath_IgnoresTrailingSeparator()
    {
        Assert.Equal(
            ContainerKey.FromPath(ContainerKind.Series, "/media/tv/Show"),
            ContainerKey.FromPath(ContainerKind.Series, "/media/tv/Show/"));
    }

    [Fact]
    public void ContainerKey_FromPath_KeepsCase()
    {
        Assert.NotEqual(
            ContainerKey.FromPath(ContainerKind.Series, "/media/tv/Show"),
            ContainerKey.FromPath(ContainerKind.Series, "/media/tv/show"));
    }

    [Fact]
    public void ContainerKey_FromNames_IsCaseAndWhitespaceInsensitive()
    {
        Assert.Equal(
            ContainerKey.FromNames(ContainerKind.MusicAlbum, "Artist ", "Album"),
            ContainerKey.FromNames(ContainerKind.MusicAlbum, "artist", " ALBUM"));
    }

    [Fact]
    public void ContainerKey_KindIsPartOfIdentity()
    {
        Assert.NotEqual(
            ContainerKey.FromPath(ContainerKind.Series, "/media/x"),
            ContainerKey.FromPath(ContainerKind.BoxSet, "/media/x"));
    }

    [Fact]
    public void ContainerKey_FromNames_PartsDoNotRunTogether()
    {
        Assert.NotEqual(
            ContainerKey.FromNames(ContainerKind.MusicAlbum, "AB", "C"),
            ContainerKey.FromNames(ContainerKind.MusicAlbum, "A", "BC"));
    }

    [Fact]
    public void ContainerKey_FromParent_KeepsCaseOfParentOnly()
    {
        var parent = ContainerKey.FromPath(ContainerKind.Series, "/media/tv/Show");

        Assert.Equal(ContainerKey.FromParent(ContainerKind.Season, parent, "one"), ContainerKey.FromParent(ContainerKind.Season, parent, " ONE"));
        Assert.NotEqual(
            ContainerKey.FromParent(ContainerKind.Season, parent, "1"),
            ContainerKey.FromParent(ContainerKind.Season, ContainerKey.FromPath(ContainerKind.Series, "/media/tv/show"), "1"));
    }

    [Fact]
    public void IdentificationResult_Best_PicksHighestConfidenceAndFirstOnTie()
    {
        var file = new ScannedFile { Path = "/a.mkv", LibraryId = Guid.NewGuid() };
        var movie = new IdentificationCandidate { Kind = MediaKind.Movie, Confidence = 0.6 };
        var episode = new IdentificationCandidate { Kind = MediaKind.Episode, Confidence = 0.6 };
        var video = new IdentificationCandidate { Kind = MediaKind.Video, Confidence = 0.2 };

        var result = new IdentificationResult { File = file, Candidates = [video, movie, episode] };

        Assert.True(result.IsAmbiguous);
        Assert.Same(movie, result.Best);
    }

    [Fact]
    public void ScanRequest_Defaults()
    {
        var request = new ScanRequest();

        Assert.Equal(ScanMode.ScanChanged, request.Mode);
        Assert.NotEqual(Guid.Empty, request.CorrelationId);
        Assert.True(request.RefreshOptions.EnableRemoteProviders);
    }
}
