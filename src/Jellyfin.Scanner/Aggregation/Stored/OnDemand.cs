using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Values that are loaded when they are needed first. Whoever asks for one while it is loaded waits for it. If loading fails,
/// the next one tries again.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TValue">The type of the values.</typeparam>
internal sealed class OnDemand<TKey, TValue>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Lazy<TValue>> _values = new();

    /// <summary>
    /// Gets a value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="load">Loads the value.</param>
    /// <returns>The value.</returns>
    public TValue Get(TKey key, Func<TKey, TValue> load)
    {
        var value = _values.GetOrAdd(key, k => new Lazy<TValue>(() => load(k), LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return value.Value;
        }
        catch
        {
            _values.TryRemove(KeyValuePair.Create(key, value));
            throw;
        }
    }

    /// <summary>
    /// Forgets a value.
    /// </summary>
    /// <param name="key">The key.</param>
    public void Remove(TKey key) => _values.TryRemove(key, out _);
}
