using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// A subtree after Stage 3.
/// </summary>
/// <param name="Source">The subtree.</param>
/// <param name="Containers">The containers, the outermost first.</param>
/// <param name="Items">The other items.</param>
/// <param name="StartedUtc">When Stage 3 started with it, in UTC.</param>
internal sealed record EnrichedSubtree(Subtree Source, IReadOnlyList<EnrichedItem> Containers, IReadOnlyList<EnrichedItem> Items, DateTime StartedUtc);
