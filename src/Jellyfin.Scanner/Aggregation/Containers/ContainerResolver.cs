using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identification;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// The steps that all containers have in common.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
internal abstract class ContainerResolver<T> : IContainerResolver
    where T : Folder, new()
{
    private readonly ContainerMetadataReader _metadata;
    private readonly CarrierInitializer _initializer;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContainerResolver{T}"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    protected ContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
    {
        Existing = existing;
        _metadata = metadata;
        _initializer = initializer;
    }

    /// <inheritdoc />
    public abstract ContainerKind Kind { get; }

    /// <summary>
    /// Gets the finder for containers in the database.
    /// </summary>
    protected ExistingContainerFinder Existing { get; }

    /// <summary>
    /// Gets the name of the file that describes the container, if there is such a file.
    /// </summary>
    protected virtual string? MetadataFileName => null;

    /// <summary>
    /// Gets the providers whose IDs belong to the container itself. A metadata file can have others as well: an album has
    /// the ID of its artist, which all albums of the artist share.
    /// </summary>
    protected virtual IReadOnlyCollection<string> IdentifyingProviders => [];

    /// <inheritdoc />
    public async ValueTask<ContainerInfo> ResolveAsync(
        ContainerKey key,
        IdentificationResult source,
        ScanContext context,
        CancellationToken cancellationToken)
    {
        var parentKey = key.Parent ?? ContainerPaths.FindParent(key.Path, source.Best.Containers);
        var parent = parentKey is null
            ? null
            : await context.Scope.GetOrAddContainerAsync(parentKey, source, context, cancellationToken).ConfigureAwait(false);

        var hints = MetadataFileName is null || key.Path is null ? ParsedMediaInfo.Empty : _metadata.Read(key.Path, MetadataFileName, context);
        var item = Create(key, source, parent, hints, context);
        var existingItem = FindExisting(key, item, parent, context);
        if (existingItem is null)
        {
            _initializer.InitializeNew(item, GetIdKey(key, item, parent), parent, context);
        }
        else
        {
            item = existingItem;
            item.Path = key.Path;
        }

        _initializer.SetParent(item, parent, context);
        SetRelations(item, parent);

        return new ContainerInfo
        {
            Key = key,
            ParentKey = parentKey,
            Item = item,
            ExistingItemId = existingItem?.Id,
            Hints = hints
        };
    }

    /// <summary>
    /// Creates the carrier for a container that the database does not have yet.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="source">A file in the container.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <param name="hints">What the metadata file says.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The carrier.</returns>
    protected virtual T Create(ContainerKey key, IdentificationResult source, ContainerInfo? parent, ParsedMediaInfo hints, ScanContext context)
    {
        var item = new T
        {
            Path = key.Path,
            Name = hints.Name ?? GetName(key, source, context),
            ProductionYear = hints.Year,
            PremiereDate = hints.PremiereDate
        };

        if (IdentifyingProviders.Count > 0)
        {
            foreach (var (provider, id) in PathProviderIds.Read(key.Name).Concat(hints.ProviderIds))
            {
                item.TrySetProviderId(provider, id);
            }
        }

        return item;
    }

    /// <summary>
    /// Gets the name of a container without a metadata file.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="source">A file in the container.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The name.</returns>
    protected virtual string GetName(ContainerKey key, IdentificationResult source, ScanContext context) => key.Name;

    /// <summary>
    /// Finds the container in the database.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="item">The carrier that is used if it is not found.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if the database does not have it.</returns>
    protected virtual T? FindExisting(ContainerKey key, T item, ContainerInfo? parent, ScanContext context)
    {
        var kind = item.GetBaseItemKind();
        if (key.Path is null)
        {
            return Existing.FindByName(key, kind, item.Name, context) as T;
        }

        var providerIds = item.ProviderIds
            .Where(i => IdentifyingProviders.Contains(i.Key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(i => i.Key, i => i.Value, StringComparer.OrdinalIgnoreCase);
        return (Existing.FindByPath(key.Path, kind) ?? Existing.FindMoved(key, kind, providerIds, context)) as T;
    }

    /// <summary>
    /// Gets what the ID of a new item is derived from.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="item">The carrier.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    /// <returns>The path, or something else that is unique.</returns>
    protected virtual string GetIdKey(ContainerKey key, T item, ContainerInfo? parent) => key.Key;

    /// <summary>
    /// Sets references to other containers besides the parent.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="parent">The parent, or <c>null</c> if it is the library root.</param>
    protected virtual void SetRelations(T item, ContainerInfo? parent)
    {
    }
}
