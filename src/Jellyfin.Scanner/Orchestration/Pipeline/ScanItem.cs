using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// An item on its way through Stage 3 and Stage 4.
/// </summary>
/// <param name="Source">The item.</param>
/// <param name="Context">The context of the root it was found in.</param>
internal sealed record ScanItem(IdentifiedItem Source, ScanContext Context);
