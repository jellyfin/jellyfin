using System;
using System.Collections.Generic;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// A subtree after Stage 3.
/// </summary>
/// <param name="Source">The subtree.</param>
/// <param name="Parts">Its parts, without the stored items that could not be enriched.</param>
/// <param name="StartedUtc">When Stage 3 started with it, in UTC.</param>
internal sealed record EnrichedSubtree(Subtree Source, IReadOnlyList<SubtreePart<EnrichedItem>> Parts, DateTime StartedUtc);
