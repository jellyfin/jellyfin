using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identity;

public class IdentityKeyTests
{
    private static readonly IdentityKey[] _keys =
    [
        IdentityKey.FromPath("/media/B"),
        IdentityKey.FromPath("/media/a"),
        IdentityKey.FromPath("/media/a/"),
        IdentityKey.FromName("Björk"),
        IdentityKey.FromName("BJÖRK "),
        IdentityKey.FromName("Bjork"),
        IdentityKey.FromProviderId("Imdb", "tt1"),
        IdentityKey.FromProviderId("IMDB", "TT1"),
        IdentityKey.FromProviderId("Tmdb", "1"),
        IdentityKey.FromFile("/a/movie.mkv", 1),
        IdentityKey.FromFile("/b/movie.mkv", 1),
        IdentityKey.Create("Plugin", "a", null),
        IdentityKey.Create("Plugin", "a", string.Empty),
        IdentityKey.Create("Plugin", "a")
    ];

    public static TheoryData<int, int> Pairs()
        => new(Enumerable.Range(0, _keys.Length).SelectMany(a => Enumerable.Range(0, _keys.Length).Select(b => (a, b))));

    [Theory]
    [MemberData(nameof(Pairs))]
    public void CompareTo_AgreesWithEverythingElse(int a, int b)
    {
        var (left, right) = (_keys[a], _keys[b]);
        var order = left.CompareTo(right);

        Assert.Equal(order == 0, left == right);
        Assert.Equal(order == 0, left.Equals(right));
        Assert.Equal(-Math.Sign(order), Math.Sign(right.CompareTo(left)));
        Assert.Equal((order < 0, order <= 0, order > 0, order >= 0), (left < right, left <= right, left > right, left >= right));
        if (order == 0)
        {
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }
    }

    [Fact]
    public void Collections_FollowTheSameRules()
    {
        Assert.Equal(_keys.ToHashSet().Count, new SortedSet<IdentityKey>(_keys).Count);
        Assert.Equal(_keys.Distinct().Count(), _keys.Order().Aggregate((Count: 0, Last: (IdentityKey?)null), (s, k) => (k == s.Last ? s.Count : s.Count + 1, k)).Count);
    }

    [Fact]
    public void Null_ComesFirst()
    {
        IdentityKey? none = null;

        Assert.True(none < _keys[0]);
        Assert.True(_keys[0] > none);
        Assert.True(none <= null);
        Assert.False(none < null);
        Assert.Equal(1, _keys[0].CompareTo(null));
    }

    [Theory]
    [InlineData("Beyoncé", "BEYONCÉ", true)]
    [InlineData("Beyoncé", " Beyoncé ", true)]
    [InlineData("Beyoncé", "Beyonce", false)]
    [InlineData("AC/DC", "ACDC", false)]
    [InlineData("P!nk", "Pnk", false)]
    public void FromName_OnlyIgnoresCase(string a, string b, bool isSame)
    {
        Assert.Equal(isSame, IdentityKey.FromName(a) == IdentityKey.FromName(b));
    }

    [Fact]
    public void FromPath_IgnoresCaseWhereTheOperatingSystemDoes()
    {
        Assert.Equal(OperatingSystem.IsWindows(), IdentityKey.FromPath("/media/Movie") == IdentityKey.FromPath("/media/movie"));
        Assert.Equal(OperatingSystem.IsWindows(), IdentityKey.PathComparer.Equals("/media/Movie", "/media/movie"));
        Assert.Equal(IdentityKey.FromPath("/media/movie"), IdentityKey.FromPath("/media/movie" + Path.DirectorySeparatorChar));
        Assert.Throws<ArgumentException>(() => IdentityKey.FromPath(string.Empty));
    }

    [Fact]
    public void FromFile_IgnoresFolder()
    {
        Assert.Equal(IdentityKey.FromFile("/a/movie.mkv", 1), IdentityKey.FromFile("/b/movie.mkv", 1));
        Assert.NotEqual(IdentityKey.FromFile("/a/movie.mkv", 1), IdentityKey.FromFile("/a/movie.mkv", 2));
        Assert.NotEqual(IdentityKey.FromFile("/a/movie.mkv", 1), IdentityKey.FromFile("/a/other.mkv", 1));
    }

    [Fact]
    public void FromProviderId_OfEpisode_HasNumber()
    {
        var first = CreateKey(new Episode { ParentIndexNumber = 1, IndexNumber = 1 });

        Assert.Equal(first, CreateKey(new Episode { ParentIndexNumber = 1, IndexNumber = 1 }));
        Assert.NotEqual(first, CreateKey(new Episode { ParentIndexNumber = 1, IndexNumber = 2 }));
        Assert.NotEqual(first, CreateKey(new Episode { ParentIndexNumber = 2, IndexNumber = 1 }));
        Assert.Equal(CreateKey(new Movie()), CreateKey(new Movie { IndexNumber = 2 }));
    }

    [Fact]
    public void Kinds_AreNeverEqual()
    {
        Assert.NotEqual(IdentityKey.FromName("A"), IdentityKey.Create("Other", "A"));
        Assert.NotEqual(IdentityKey.Create("Other", "a", "b"), IdentityKey.Create("Other", "ab"));
        Assert.NotEqual(IdentityKey.Create("Other", "a"), IdentityKey.Create("Other", "A"));
    }

    private static IdentityKey CreateKey(MediaBrowser.Controller.Entities.BaseItem item) => IdentityKey.FromProviderId(ItemIdentity.FromItem(item), "Tvdb", "1");
}
