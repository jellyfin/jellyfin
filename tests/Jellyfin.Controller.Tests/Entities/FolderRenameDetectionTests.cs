using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

/// <summary>
/// Covers <see cref="Folder.FindRenamedItem"/>, which pairs a removed item with the new item a
/// renamed file turned into so collection and playlist references can follow the file.
/// </summary>
public class FolderRenameDetectionTests
{
    [Fact]
    public void FindRenamedItem_SameTypeAndSize_ReturnsNewItem()
    {
        var removed = new Movie { Path = "/m/old.mkv", Size = 1234 };
        var added = new Movie { Path = "/m/new.mkv", Size = 1234 };

        var result = Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { added });

        Assert.Same(added, result);
    }

    [Fact]
    public void FindRenamedItem_DifferentSize_ReturnsNull()
    {
        var removed = new Movie { Path = "/m/old.mkv", Size = 1234 };
        var added = new Movie { Path = "/m/new.mkv", Size = 4321 };

        Assert.Null(Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { added }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void FindRenamedItem_UnknownSize_ReturnsNull(long? size)
    {
        var removed = new Movie { Path = "/m/old.mkv", Size = size };
        var added = new Movie { Path = "/m/new.mkv", Size = size };

        Assert.Null(Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { added }));
    }

    [Fact]
    public void FindRenamedItem_DifferentType_ReturnsNull()
    {
        var removed = new Movie { Path = "/m/old.mkv", Size = 1234 };
        var added = new Video { Path = "/m/new.mkv", Size = 1234 };

        Assert.Null(Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { added }));
    }

    [Fact]
    public void FindRenamedItem_AmbiguousNewItems_ReturnsNull()
    {
        var removed = new Movie { Path = "/m/old.mkv", Size = 1234 };
        var addedA = new Movie { Path = "/m/a.mkv", Size = 1234 };
        var addedB = new Movie { Path = "/m/b.mkv", Size = 1234 };

        Assert.Null(Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { addedA, addedB }));
    }

    [Fact]
    public void FindRenamedItem_AmbiguousRemovedItems_ReturnsNull()
    {
        var removedA = new Movie { Path = "/m/a.mkv", Size = 1234 };
        var removedB = new Movie { Path = "/m/b.mkv", Size = 1234 };
        var added = new Movie { Path = "/m/new.mkv", Size = 1234 };

        Assert.Null(Folder.FindRenamedItem(removedA, new List<BaseItem> { removedA, removedB }, new List<BaseItem> { added }));
    }

    [Fact]
    public void FindRenamedItem_Folder_ReturnsNull()
    {
        var removed = new Folder { Path = "/m/old", Size = 1234 };
        var added = new Folder { Path = "/m/new", Size = 1234 };

        Assert.Null(Folder.FindRenamedItem(removed, new List<BaseItem> { removed }, new List<BaseItem> { added }));
    }
}
