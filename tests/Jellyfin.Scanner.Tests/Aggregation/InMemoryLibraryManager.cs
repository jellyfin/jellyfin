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

    private readonly Mock<ILibraryManager> _mock = new(MockBehavior.Strict);

    public InMemoryLibraryManager(params IEnumerable<BaseItem> items)
    {
        Items = items.ToList();
        _mock.Setup(m => m.GetNewItemId(It.IsAny<string>(), It.IsAny<Type>())).Returns((string key, Type type) => GetId(key, type));
        _mock.Setup(m => m.FindByPath(It.IsAny<string>(), It.IsAny<bool?>())).Returns((string path, bool? _) => Items.Find(i => i.IsFolder && i.Path == path));
        _mock.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>())).Returns((InternalItemsQuery query) => Find(query));
    }

    public ILibraryManager Object => _mock.Object;

    public List<BaseItem> Items { get; }

    /// <summary>
    /// Gets the queries that were made.
    /// </summary>
    public ConcurrentQueue<InternalItemsQuery> Queries { get; } = new();

    /// <summary>
    /// Gets or sets an action that runs before each query.
    /// </summary>
    public Action? BeforeQuery { get; set; }

    public static Guid GetId(string key, Type type) => (type.FullName + key).GetMD5();

    private List<BaseItem> Find(InternalItemsQuery query)
    {
        Queries.Enqueue(query);
        BeforeQuery?.Invoke();

        return Items
            .Where(i => query.IncludeItemTypes.Contains(i.GetBaseItemKind()))
            .Where(i => query.Path is null || i.Path == query.Path)
            .Where(i => query.Name is null || string.Equals(i.Name, query.Name, StringComparison.OrdinalIgnoreCase))
            .Where(i => query.Recursive || query.ParentId.Equals(Guid.Empty) || i.ParentId.Equals(query.ParentId))
            .Where(i => query.HasAnyProviderId is null || query.HasAnyProviderId.Any(id => i.ProviderIds.TryGetValue(id.Key, out var value) && value == id.Value))
            .Select(i => (BaseItem)_clone.Invoke(i, null)!) // A query always creates new objects.
            .ToList();
    }
}
