using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Sidecars;

/// <summary>
/// What an NFO or XML file says about the identity of an item.
/// </summary>
/// <param name="RootElement">The name of the root element in lower case, such as <c>movie</c> or <c>episodedetails</c>.
/// <c>null</c> if the file only holds links.</param>
/// <param name="Info">The fields. In a <c>season.nfo</c>, the season number is the index number.</param>
internal sealed record SidecarHints(string? RootElement, ParsedMediaInfo Info);
