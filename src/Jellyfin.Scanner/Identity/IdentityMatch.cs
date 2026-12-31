using System;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// An item that is the same as another one. The best match sorts first.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
/// <param name="Item">The item.</param>
/// <param name="Rank">The position of the provider that found it. Lower is more certain.</param>
/// <param name="Path">The path of the item, which decides between equally certain ones, so that the order is always the same.</param>
internal sealed record IdentityMatch<T>(T Item, int Rank, IdentityKey? Path) : IComparable<IdentityMatch<T>>
{
    /// <inheritdoc />
    public int CompareTo(IdentityMatch<T>? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byRank = Rank.CompareTo(other.Rank);
        return byRank != 0 ? byRank : Path == other.Path ? 0 : Path < other.Path ? -1 : 1;
    }
}
