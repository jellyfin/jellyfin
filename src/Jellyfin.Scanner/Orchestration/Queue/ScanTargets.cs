using System;
using System.Collections.Generic;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// What a request reads or changes.
/// </summary>
/// <param name="LibraryIds">The libraries. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</param>
/// <param name="ItemIds">For a refresh of items, the items and those that a refresh of them includes outside them, such as the
/// albums of an artist without a folder. What is in them is not listed. Empty for scans of libraries and paths.</param>
internal sealed record ScanTargets(IReadOnlySet<Guid> LibraryIds, IReadOnlyCollection<Guid> ItemIds);
