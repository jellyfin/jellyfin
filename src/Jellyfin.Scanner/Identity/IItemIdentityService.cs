using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// The only place of the scanner that decides whether two items are the same. What that means for them, such as that a file was
/// moved or that two folders are one series, is up to those who ask.
/// </summary>
internal interface IItemIdentityService
{
    /// <summary>
    /// Makes items searchable by what identifies them.
    /// </summary>
    /// <typeparam name="T">The type of the items.</typeparam>
    /// <param name="items">The items.</param>
    /// <param name="describe">Tells what is known about an item.</param>
    /// <returns>The index.</returns>
    IdentityIndex<T> CreateIndex<T>(IEnumerable<T> items, Func<T, ItemIdentity> describe);

    /// <summary>
    /// Finds out which items that were found are stored already. Each one is matched at most once. All matches of one
    /// <see cref="IItemIdentityProvider"/> come before those of the next one, so the most certain ones win.
    /// </summary>
    /// <typeparam name="TFound">The type of the found items.</typeparam>
    /// <typeparam name="TStored">The type of the stored items.</typeparam>
    /// <param name="found">The found items.</param>
    /// <param name="describeFound">Tells what is known about a found item.</param>
    /// <param name="stored">The stored items.</param>
    /// <param name="describeStored">Tells what is known about a stored item.</param>
    /// <returns>The matches.</returns>
    IReadOnlyList<(TFound Found, TStored Stored)> Match<TFound, TStored>(
        IEnumerable<TFound> found,
        Func<TFound, ItemIdentity> describeFound,
        IEnumerable<TStored> stored,
        Func<TStored, ItemIdentity> describeStored);

    /// <summary>
    /// Checks whether two items are the same.
    /// </summary>
    /// <param name="a">An item.</param>
    /// <param name="b">Another item.</param>
    /// <returns><c>true</c> if any <see cref="IItemIdentityProvider"/> says so.</returns>
    bool IsSame(ItemIdentity a, ItemIdentity b);

    /// <summary>
    /// Checks whether two containers are the same, given that they are in the same one, such as two seasons of a series.
    /// </summary>
    /// <param name="a">A container.</param>
    /// <param name="b">Another container.</param>
    /// <returns><c>true</c> if they have the same number or folder name.</returns>
    bool IsSameChild(ItemIdentity a, ItemIdentity b);
}
