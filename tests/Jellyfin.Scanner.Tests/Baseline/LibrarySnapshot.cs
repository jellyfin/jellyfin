using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Describes the items a scan left in the database, one line per item: type, path, then every value that is set.
/// Paths are relative to the library and use forward slashes.
/// </summary>
internal static class LibrarySnapshot
{
    public static IReadOnlyList<string> Create(ILibraryManager libraryManager, FixtureLibrary library)
    {
        return libraryManager.GetItemList(new InternalItemsQuery { Recursive = true })
            .Where(item => item is not (AggregateFolder or UserRootFolder or CollectionFolder) && !IsLibraryRoot(item, library))
            .Select(item => Describe(item, library))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string Describe(BaseItem item, FixtureLibrary library)
    {
        var values = new List<string> { item.GetType().Name };
        Add("Path", Relative(item.Path, library));
        Add("Name", item.Name);
        Add("Parent", item.GetParent() is { } parent && !IsLibraryRoot(parent, library) ? Identify(parent, library) : null);
        Add("Owner", item.OwnerId.Equals(Guid.Empty) ? null : Identify(item.GetOwner(), library));
        Add("Extra", item.ExtraType);
        Add("Year", item.ProductionYear);
        Add("Season", item.ParentIndexNumber);
        Add("Index", item.IndexNumber);
        Add("IndexEnd", (item as Episode)?.IndexNumberEnd);
        Add("Virtual", item.IsVirtualItem ? true : null);
        if (item is Video video)
        {
            Add("VideoType", video.VideoType == VideoType.VideoFile ? null : video.VideoType);
            Add("3D", video.Video3DFormat);
            AddList("Parts", video.AdditionalParts.Select(p => Relative(p, library)));
            AddList("Versions", video.LocalAlternateVersions.Select(p => Relative(p, library)));
        }

        AddList("Ids", item.ProviderIds.Select(id => $"{id.Key}={id.Value}").Order(StringComparer.Ordinal));
        AddList("Genres", item.Genres.Order(StringComparer.Ordinal));

        // Items that were saved without studios load with a single empty one.
        AddList("Studios", item.Studios.Where(studio => studio.Length > 0).Order(StringComparer.Ordinal));
        return string.Join(" | ", values);

        void Add(string name, object? value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(text))
            {
                values.Add($"{name}: {text}");
            }
        }

        void AddList(string name, IEnumerable<string?> list) => Add(name, string.Join(", ", list));
    }

    private static string? Identify(BaseItem? item, FixtureLibrary library)
        => item is null ? "(missing)" : Relative(item.Path, library) ?? item.Name;

    private static bool IsLibraryRoot(BaseItem item, FixtureLibrary library)
        => string.Equals(item.Path, library.RootPath, StringComparison.Ordinal);

    private static string? Relative(string? path, FixtureLibrary library)
        => string.IsNullOrEmpty(path) ? null : Path.GetRelativePath(library.RootPath, path).Replace('\\', '/');
}
