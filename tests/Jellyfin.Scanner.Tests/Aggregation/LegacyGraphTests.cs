using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

/// <summary>
/// Compares the items of Stage 2.5 with the ones the legacy scanner saves for the same library.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public class LegacyGraphTests
{
    public static TheoryData<string> LibraryNames => [.. FixtureLibrary.All.Select(l => l.Name)];

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task NewLibrary_GivesSameItemsAsLegacyScanner(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        await using var legacy = new LegacyScannerHost(library);
        await legacy.ScanAsync(TestContext.Current.CancellationToken);

        // Same IDs and library root, but nothing in it yet.
        var emptyLibrary = new Mock<ILibraryManager>();
        emptyLibrary.Setup(m => m.GetNewItemId(It.IsAny<string>(), It.IsAny<Type>())).Returns(legacy.LibraryManager.GetNewItemId);
        emptyLibrary.Setup(m => m.FindByPath(library.RootPath, true)).Returns(legacy.LibraryManager.FindByPath(library.RootPath, true));
        emptyLibrary.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([]);

        using var host = CreateHost(library, legacy, emptyLibrary.Object);
        var items = await host.BuildAsync();
        var containers = host.Context.Scope.GetContainers();

        Assert.All(containers, c => Assert.True(c.IsNew));
        Assert.Equal(
            GetLegacyItems(legacy, library).Select(i => Describe(i, library)).Order(StringComparer.Ordinal),
            items.Select(i => i.Item).Concat(containers.Select(c => c.Item)).Select(i => Describe(i, library)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(LibraryNames))]
    public async Task ExistingLibrary_FindsAllContainers(string libraryName)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);
        await using var legacy = new LegacyScannerHost(library);
        await legacy.ScanAsync(TestContext.Current.CancellationToken);

        using var host = CreateHost(library, legacy, legacy.LibraryManager, new KnownItemIndex(legacy.GetService<IItemRepository>()));
        await host.BuildAsync();
        var containers = host.Context.Scope.GetContainers();

        Assert.Equal(
            GetLegacyItems(legacy, library).OfType<Folder>().Select(i => $"{i.Id} {i.Name} {i.ParentId} {i.Path}").Order(StringComparer.Ordinal),
            containers.Select(c => $"{c.ExistingItemId} {c.Item.Name} {c.Item.ParentId} {c.Item.Path}").Order(StringComparer.Ordinal));
        Assert.All(containers, c => Assert.NotSame(legacy.LibraryManager.GetItemById(c.Item.Id), c.Item));
    }

    private static IdentificationHost CreateHost(FixtureLibrary library, LegacyScannerHost legacy, ILibraryManager libraryManager, IKnownItemIndex? knownItems = null)
        => new(library.RootPath, library.CollectionType, library.Files, libraryManager, legacy.Localization, legacy.LibraryId, knownItems);

    private static IEnumerable<BaseItem> GetLegacyItems(LegacyScannerHost legacy, FixtureLibrary library)
        => legacy.LibraryManager.GetItemList(new InternalItemsQuery { Recursive = true, DtoOptions = new DtoOptions(true) })
            .Where(i => i is not (AggregateFolder or UserRootFolder or CollectionFolder) && i.Path != library.RootPath)

            // The folder has no media in it, and the new scanner starts with the media.
            .Where(i => i.Name != "Partial Download (2022)");

    // Everything that links items or comes from the file, but no metadata.
    private static string Describe(BaseItem item, FixtureLibrary library)
    {
        var line = $"{item.GetType().Name} {(item.Path is null ? item.Name : Path.GetRelativePath(library.RootPath, item.Path))} Id={item.Id} Parent={item.ParentId} Owner={item.OwnerId}"
            + $" Extra={item.ExtraType} Shortcut={item.IsShortcut} Size={item.Size} Modified={(item.Path is null ? null : item.DateModified.ToString("u", CultureInfo.InvariantCulture))}";
        return item switch
        {
            Episode e => $"{line} Series={e.SeriesId} Season={e.SeasonId} {e.SeasonName} Number={e.ParentIndexNumber}x{e.IndexNumber}-{e.IndexNumberEnd}",
            Season s => $"{line} Series={s.SeriesId} Number={s.IndexNumber} {s.Name}",
            Video v => $"{line} Type={v.VideoType} Iso={v.IsoType} 3D={v.Video3DFormat} Stub={v.IsPlaceHolder} Parts={string.Join(',', v.AdditionalParts)} Versions={string.Join(',', v.LocalAlternateVersions)}",
            _ => line
        };
    }
}
