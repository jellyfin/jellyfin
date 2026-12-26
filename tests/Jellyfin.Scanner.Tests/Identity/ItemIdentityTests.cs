using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identity;

public class ItemIdentityTests
{
    public static TheoryData<BaseItem, string[]> Items()
        => new()
        {
            { new Movie(), ["MusicBrainzAlbum", "MusicBrainzArtist", "MusicBrainzTrack", "Plugin", "Tmdb"] },
            { new Series(), ["MusicBrainzAlbum", "MusicBrainzArtist", "MusicBrainzTrack", "Plugin", "Tmdb"] },
            { new MusicAlbum(), ["MusicBrainzAlbum"] },
            { new MusicArtist(), ["MusicBrainzArtist"] },
            { new Audio(), ["MusicBrainzTrack"] },
            { new AudioBook(), [] },
            { new Movie { ExtraType = ExtraType.Trailer }, [] }
        };

    [Theory]
    [MemberData(nameof(Items))]
    public void ProviderIds_AreAboutTheItemItself(BaseItem item, string[] expected)
    {
        foreach (var provider in new[] { "Tmdb", "TmdbCollection", "MusicBrainzAlbum", "MusicBrainzArtist", "MusicBrainzTrack", "Plugin" })
        {
            item.ProviderIds[provider] = "1";
        }

        Assert.Equal(expected, ItemIdentity.FromItem(item).ProviderIds.Keys.Order());
    }

    [Fact]
    public void UnknownValues_AreLeftOut()
    {
        var item = new Movie { Path = string.Empty, Name = string.Empty, Size = 0 };
        item.ProviderIds["Imdb"] = "0";
        item.ProviderIds["Tmdb"] = " ";

        var identity = ItemIdentity.FromItem(item);

        Assert.Equal((null, null, null, null), (identity.Path, identity.Name, identity.Size, identity.DateModifiedUtc));
        Assert.Empty(identity.ProviderIds);
    }

    [Fact]
    public void KnownItem_IsDescribedLikeTheItem()
    {
        var item = new Series { Path = "/tv/Show", IndexNumber = 3, ProviderIds = new Dictionary<string, string> { ["Tvdb"] = "1", ["Imdb"] = "0" } };
        var known = new KnownItem(Guid.NewGuid(), typeof(Series).FullName!, item.Path, Guid.Empty) { IndexNumber = 3, ProviderIds = item.ProviderIds.ToList() };

        var (a, b) = (ItemIdentity.FromItem(item), ItemIdentity.FromKnownItem(known));

        Assert.Equal((a.Type, a.Path, a.IndexNumber), (b.Type, b.Path, b.IndexNumber));
        Assert.Equal([new("Tvdb", "1")], a.ProviderIds);
        Assert.Equal(a.ProviderIds, b.ProviderIds);
    }
}
