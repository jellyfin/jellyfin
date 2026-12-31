using System.Collections.Generic;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Items that have to be stored together, because they refer to each other. They do not depend on any other part.
/// </summary>
/// <typeparam name="T">The type of the items, which depends on the stage they are in.</typeparam>
/// <param name="Containers">The containers, the outermost first.</param>
/// <param name="Items">The other items.</param>
internal sealed record SubtreePart<T>(IReadOnlyList<T> Containers, IReadOnlyList<T> Items);
