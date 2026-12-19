using System.Collections.Generic;

namespace Jellyfin.Scanner.Tests.Parity;

/// <summary>
/// All differences between the scanners that are intended.
/// </summary>
internal static class AllowedDifferences
{
    private const string EmptyFolders = @"(Partial Download \(2022\)|Star Wars \(1977\)|Frank Herbert/Dune|CD2)";

    /// <summary>
    /// Gets the differences.
    /// </summary>
    public static IReadOnlyList<AllowedDifference> All { get; } =
    [
        new(
            "The work for Stage 5 is stored with the item. The legacy scanner has no such queue.",
            @"^\+ PostProcessingJobs "),
        new(
            "The items of genres and studios are stored with the first item that has them. The legacy scanner does that in its post-scan tasks, which create folders on the disk and so do not run in this test.",
            @"^\+ BaseItems \| (Genre|MusicGenre|Studio) "),
        new(
            "The new scanner starts with the media, so it does not store folders without any.",
            $@"^- BaseItems \| Folder ~/([^|]*/)?{EmptyFolders} \|",
            $@"^- AncestorIds .*\| ItemId: Folder ~/([^|]*/)?{EmptyFolders}$"),
        new(
            "The list of paths of the root is worked out again whenever the folder is loaded. Only the legacy scanner also stores it.",
            @"^[-+] BaseItems \| AggregateFolder [^|]* \| Data: "),
        new(
            "The legacy scanner stores an empty studio after the last one.",
            @"^[-+] BaseItems \| [^|]* \| Studios: "),
        new(
            "Extras get the genres and studios of their owner right away. The legacy scanner copies them before the owner has any, and catches up in a later scan.",
            @"^\+ BaseItems \| (Trailer|Video) ~/(Inception|Breaking Bad)[^|]* \| Genres: ",
            @"^\+ ItemValuesMap \| ItemId: (Trailer|Video) ~/(Inception|Breaking Bad)"),
        new(
            "Versions and parts have the name of the video they belong to. The legacy scanner names them after their file, without the year.",
            @"^[-+] BaseItems \| (Movie|Video) ~/(Blade Runner[^|]*Theatrical|Kill Bill[^|]*cd2)\.\w+ \| (Name|CleanName|SortName): "),
        new(
            "A part is in the folder of its video, which is how the next scan knows that its file is stored. Its owner keeps it out of lists.",
            @"^\+ BaseItems \| Video ~/Kill Bill[^|]*cd2\.avi \| (ParentId|TopParentId): ",
            @"^\+ AncestorIds .*\| ItemId: Video ~/Kill Bill[^|]*cd2\.avi$"),
        new(
            "A video in a folder that is an item itself, such as a season, shares the folder, even if it is the only one. If the legacy scanner finds no second one, deleting the video deletes the whole folder.",
            @"^[-+] BaseItems \| (Episode|Video) [^|]* \| IsInMixedFolder: "),
        new(
            "A season without a folder has no file whose date it could have. The legacy scanner stores the time of the scan.",
            @"^- BaseItems \| Season Season [^|]* \| DateModified: "),
        new(
            "The key of a season follows from the IDs of the series. In the first scan, the legacy scanner does not know them yet.",
            @"^[-+] BaseItems \| Season ~/Breaking Bad[^|]* \| PresentationUniqueKey: "),
        new(
            "Chapters of an audiobook are numbered, so they are sorted like in the book. The legacy scanner only sorts them by name.",
            @"^[-+] BaseItems \| AudioBook [^|]* \| (IndexNumber|SortName): ")
    ];
}
