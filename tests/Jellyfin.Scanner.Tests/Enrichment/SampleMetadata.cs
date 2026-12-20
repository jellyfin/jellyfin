using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Sets and compares all metadata of an item, so that a property that is missing somewhere is noticed.
/// </summary>
internal static class SampleMetadata
{
    // What the item is and where it belongs, rather than what is known about it.
    private static readonly HashSet<string> _identity = new(StringComparer.Ordinal)
    {
        nameof(BaseItem.Id), nameof(BaseItem.Path), nameof(BaseItem.ParentId), nameof(BaseItem.OwnerId), nameof(BaseItem.ChannelId),
        nameof(BaseItem.DateModified), nameof(BaseItem.DateLastRefreshed), nameof(BaseItem.DateLastSaved), nameof(BaseItem.Size),
        nameof(BaseItem.ExtraType), nameof(BaseItem.IsLocked), nameof(BaseItem.IsVirtualItem), nameof(BaseItem.IsInMixedFolder), nameof(BaseItem.ServiceName),
        nameof(BaseItem.ExternalId), nameof(BaseItem.ExternalSeriesId), nameof(BaseItem.PresentationUniqueKey), nameof(BaseItem.SortName),
        nameof(Video.PrimaryVersionId), nameof(Video.LocalAlternateVersions), nameof(Video.AdditionalParts), nameof(Video.IsPlaceHolder), nameof(Video.VideoType), nameof(Video.IsoType),
        "SeriesId", "SeasonId", "SeriesPresentationUniqueKey", "SeasonName", "IsRoot", "OwnerUserId", "OpenAccess", "IsShortcut", "ShortcutPath",
        "PhysicalFolderIds", "PhysicalLocationsList", "DateLastMediaAdded", "LibraryFolderIds"
    };

    /// <summary>
    /// Gives every property a value that depends on the source, except for a part of them that differs from source to source.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="item">The item.</param>
    /// <param name="source">The number of the source, from 1.</param>
    /// <returns>The source item with data.</returns>
    public static T Fill<T>(T item, int source)
        where T : BaseItem
    {
        var index = 0;
        foreach (var property in GetProperties(item.GetType()).Where(p => !_identity.Contains(p.Name)))
        {
            index++;
            if ((index + source) % 4 != 0 && CreateValue(property, (source * 100) + (index % 50)) is { } value)
            {
                property.SetValue(item, value);
            }
        }

        // Every source knows one of its own, and all know the same one with another value.
        item.ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Shared"] = source.ToString(CultureInfo.InvariantCulture),
            ["Source" + source] = "1"
        };
        return item;
    }

    public static MetadataResult<T> CreateResult<T>(int source)
        where T : BaseItem, new()
    {
        var result = new MetadataResult<T> { HasMetadata = true, Item = Fill(new T(), source) };
        result.AddPerson(new PersonInfo { Name = "Shared Actor", Type = PersonKind.Actor, Role = "Role " + source });
        result.AddPerson(new PersonInfo { Name = "Actor " + source, Type = PersonKind.Actor });
        return result;
    }

    /// <summary>
    /// Lists the values of an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>One line per property.</returns>
    public static IEnumerable<string> Describe(BaseItem item)
        => GetProperties(item.GetType())
            .Where(p => p.Name is not (nameof(BaseItem.DateLastRefreshed) or nameof(BaseItem.DateLastSaved) or "DateLastMediaAdded"))
            .Select(p => $"{p.Name}: {Format(p.GetValue(item))}");

    /// <summary>
    /// Describes which sources each value of an item has come from.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="item">The item.</param>
    /// <returns>
    /// The properties in alphabetical order, with the sum of 1, 2, 4 and 8 for the first four sources in hexadecimal. Zero is for a
    /// value that no source has, and a hyphen for none. If sources have the same value, all of them count.
    /// </returns>
    public static IReadOnlyList<(string Property, char Sources)> DescribeSources<T>(T item)
        where T : BaseItem, new()
    {
        var sources = Enumerable.Range(1, 4).Select(s => Fill(new T(), s)).ToList();
        return GetProperties(typeof(T)).Where(p => !_identity.Contains(p.Name)).Select(p => (p.Name, Find(p))).ToList();

        char Find(PropertyInfo property)
        {
            var values = Split(property, item);
            return values.Length == 0 ? '-' : "0123456789ABCDEF"[Enumerable.Range(0, 4).Where(s => Split(property, sources[s]).Intersect(values).Any()).Sum(s => 1 << s)];
        }
    }

    public static IEnumerable<string> Describe(IEnumerable<PersonInfo> people)
        => people.Select(p => $"{p.Name} | {p.Type} | {p.Role}");

    private static IEnumerable<PropertyInfo> GetProperties(Type type)
        => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.CanRead && p.GetSetMethod() is not null && p.GetIndexParameters().Length == 0)
            .Where(p => p.Name is not (nameof(Folder.Children) or nameof(BaseItem.UserData)))
            .DistinctBy(p => p.Name)
            .OrderBy(p => p.Name, StringComparer.Ordinal);

    private static object? CreateValue(PropertyInfo property, int number)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var text = $"{property.Name} {number}";
        return type switch
        {
            _ when type == typeof(string) => text,
            _ when type == typeof(int) => number,
            _ when type == typeof(long) => (long)number,
            _ when type == typeof(float) => (float)number,
            _ when type == typeof(double) => (double)number,
            _ when type == typeof(bool) => true,
            _ when type == typeof(DateTime) => new DateTime(1900 + (number % 100), 1, 1, 0, 0, 0, DateTimeKind.Utc),
            _ when type.IsEnum => Enum.GetValues(type).GetValue(1 + (number % (Enum.GetValues(type).Length - 1))),
            _ when type.IsAssignableFrom(typeof(string[])) => new[] { text, property.Name },
            _ when type.IsAssignableFrom(typeof(DayOfWeek[])) => new[] { (DayOfWeek)(number % 7) },
            _ when type.IsAssignableFrom(typeof(MediaUrl[])) => new[] { new MediaUrl { Name = text, Url = "https://trailers.example/" + number } },
            _ => null
        };
    }

    private static string[] Split(PropertyInfo property, BaseItem item) => Format(property.GetValue(item)).Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private static string Format(object? value)
        => value switch
        {
            null => string.Empty,
            string text => text,
            IDictionary<string, string> pairs => string.Join(", ", pairs.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")),
            ItemImageInfo image => $"{image.Type} {image.Path}",
            MediaUrl url => $"{url.Name} {url.Url}",
            LinkedChild child => $"{child.ItemId}",
            IEnumerable values => string.Join(", ", values.Cast<object?>().Select(Format)),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
}
