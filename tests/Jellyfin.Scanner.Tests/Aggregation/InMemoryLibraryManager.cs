using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Moq;

namespace Jellyfin.Scanner.Tests.Aggregation;

/// <summary>
/// The read methods of the library manager that Stage 2.5 uses, on a list of items. Any other call fails.
/// </summary>
internal sealed class InMemoryLibraryManager
{
    private static readonly MethodInfo _clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public InMemoryLibraryManager(params IEnumerable<BaseItem> items)
    {
        Items = items.ToList();
        KnownItems = new InMemoryKnownItems(() => Items);
        Mock.Setup(m => m.GetNewItemId(It.IsAny<string>(), It.IsAny<Type>())).Returns((string key, Type type) => GetId(key, type));
        Mock.Setup(m => m.FindByPath(It.IsAny<string>(), It.IsAny<bool?>())).Returns((string path, bool? _) => Items.Find(i => i.IsFolder && i.Path == path));
        Mock.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>())).Returns((InternalItemsQuery query) => Find(query));
    }

    public ILibraryManager Object => Mock.Object;

    /// <summary>
    /// Gets the mock, for tests that need more methods.
    /// </summary>
    public Mock<ILibraryManager> Mock { get; } = new(MockBehavior.Strict);

    public List<BaseItem> Items { get; }

    /// <summary>
    /// Gets the index of the items.
    /// </summary>
    public InMemoryKnownItems KnownItems { get; }

    /// <summary>
    /// Gets what is in the cache of the library manager, which is preferred over what is stored.
    /// </summary>
    public ConcurrentDictionary<Guid, BaseItem> Cache { get; } = new();

    /// <summary>
    /// Gets the stored people by item.
    /// </summary>
    public Dictionary<Guid, IReadOnlyList<PersonInfo>> People { get; } = [];

    /// <summary>
    /// Gets the queries that were made.
    /// </summary>
    public ConcurrentQueue<InternalItemsQuery> Queries { get; } = new();

    /// <summary>
    /// Gets or sets an action that runs before each query.
    /// </summary>
    public Action? BeforeQuery { get; set; }

    public static Guid GetId(string key, Type type) => (type.FullName + key).GetMD5();

    public static T Clone<T>(T item)
        where T : BaseItem
    {
        var clone = (T)_clone.Invoke(item, null)!;
        clone.ProviderIds = new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase);
        return clone;
    }

    private List<BaseItem> Find(InternalItemsQuery query)
    {
        Queries.Enqueue(query);
        BeforeQuery?.Invoke();

        return Items
            .Where(i => query.ItemIds.Length == 0 || query.ItemIds.Contains(i.Id))
            .Where(i => query.IncludeItemTypes.Contains(i.GetBaseItemKind()) || (query.IncludeItemTypes.Length == 0 && query.ItemIds.Length > 0))
            .Where(i => query.Path is null || i.Path == query.Path)
            .Where(i => query.Name is null || string.Equals(i.Name, query.Name, StringComparison.OrdinalIgnoreCase))
            .Where(i => query.Recursive || query.ParentId.Equals(Guid.Empty) || i.ParentId.Equals(query.ParentId))
            .Where(i => query.HasAnyProviderId is null || query.HasAnyProviderId.Any(id => i.ProviderIds.TryGetValue(id.Key, out var value) && value == id.Value))
            .Where(i => query.HasAnyProviderIds is null || query.HasAnyProviderIds.Any(ids => i.ProviderIds.TryGetValue(ids.Key, out var value) && ids.Value.Contains(value)))
            .Select(Clone) // A query always creates new objects.
            .ToList();
    }
}
