using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Remembers what was worked out about a folder, so that it is not repeated for every file in it.
/// </summary>
/// <remarks>
/// The values live as long as the scan. Files arrive folder by folder, so once the cache is full, what is in it is
/// hardly needed any more and it starts over.
/// </remarks>
/// <typeparam name="T">The type of the values.</typeparam>
internal sealed class FolderCache<T>
    where T : class
{
    private const int Capacity = 1000;

    private readonly ConditionalWeakTable<ScanContext, ConcurrentDictionary<string, T>> _scans = new();

    /// <summary>
    /// Gets a value, or creates it. Nothing is remembered if <paramref name="create"/> throws.
    /// </summary>
    /// <param name="context">The scan context.</param>
    /// <param name="key">The key.</param>
    /// <param name="create">Creates the value. Can run more than once when several files ask at the same time.</param>
    /// <returns>The value.</returns>
    public T GetOrCreate(ScanContext context, string key, Func<T> create)
    {
        var values = _scans.GetValue(context, _ => new ConcurrentDictionary<string, T>(StringComparer.Ordinal));
        if (values.TryGetValue(key, out var value))
        {
            return value;
        }

        value = create();
        if (values.Count >= Capacity)
        {
            values.Clear();
        }

        return values.GetOrAdd(key, value);
    }
}
