using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation.Containers;
using Jellyfin.Scanner.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Stage 2.5: joins identified files with their containers.
/// </summary>
internal sealed class IdentifiedItemBuilder : IDisposable
{
    private readonly CarrierFactory _carriers;
    private readonly CarrierInitializer _initializer;
    private readonly ExtraOwners _extraOwners;
    private readonly ReaderWriterLockSlim _dateLock = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentifiedItemBuilder"/> class.
    /// </summary>
    /// <param name="carriers">The carrier factory.</param>
    /// <param name="initializer">The carrier initializer.</param>
    /// <param name="extraOwners">The links between extras and owners.</param>
    public IdentifiedItemBuilder(CarrierFactory carriers, CarrierInitializer initializer, ExtraOwners extraOwners)
    {
        _carriers = carriers;
        _initializer = initializer;
        _extraOwners = extraOwners;
    }

    /// <summary>
    /// Builds the item for the best candidate of a file and records the file in the scope.
    /// </summary>
    /// <param name="result">The result of Stage 2.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The item, or <c>null</c> if the file is not an item of its own.</returns>
    public async ValueTask<IdentifiedItem?> BuildAsync(IdentificationResult result, ScanContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);

        if (result.Candidates.Count == 0)
        {
            return null;
        }

        var file = result.File;
        var candidate = result.Best;
        if (_carriers.Create(file, candidate, context) is not { } item)
        {
            return null;
        }

        var containers = new List<ContainerInfo>();
        foreach (var key in candidate.Containers.Where(c => c.Kind != ContainerKind.ExtrasOwner))
        {
            containers.Add(await context.Scope.GetOrAddContainerAsync(key, result, context, cancellationToken).ConfigureAwait(false));
        }

        var parentKey = ContainerPaths.FindParent(file.Path, candidate.Containers);
        var parent = parentKey is null ? null : containers.Find(c => c.Key.Equals(parentKey));
        if (file.KnownItemId is { } knownItemId)
        {
            item.Id = knownItemId;
        }
        else
        {
            _initializer.InitializeNew(item, file.Path, parent, context);
        }

        var containerItems = containers.Select(c => c.Item).ToList();
        foreach (var container in containers.Where(c => c.Key.Path is not null))
        {
            _extraOwners.AddOwner(container.Key.Path!, container.Item, containerItems, context.Scope);
        }

        var ownerPath = candidate.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)?.Path;
        if (ownerPath is not null)
        {
            _extraOwners.SetOwner(item, ownerPath, context.Scope);
        }
        else
        {
            _initializer.SetParent(item, parent, context);

            // The item of a known file has no metadata yet, so nobody may get it instead of the stored one.
            _extraOwners.AddOwner(file.Path, item, file.KnownItemId is null ? [item, .. containerItems] : containerItems, context.Scope);
        }

        if (item is Episode episode)
        {
            SetSeries(episode, containers);
        }

        if (file.KnownItemId is null)
        {
            SetDateLastMediaAdded(containers, item.DateCreated);
        }

        context.Scope.AddItem(result);
        return new IdentifiedItem
        {
            Item = item,
            Identification = result,
            Candidate = candidate,
            Containers = containers,
            ExistingItemId = file.KnownItemId
        };
    }

    /// <summary>
    /// Builds the item for a container, so that it can go through the next stages like any other.
    /// </summary>
    /// <param name="container">The container.</param>
    /// <param name="scope">The scope it was resolved in.</param>
    /// <returns>The item.</returns>
    public static IdentifiedItem BuildContainer(ContainerInfo container, FileScanScope scope)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(scope);

        var parents = new List<ContainerInfo>();
        for (var key = container.ParentKey; key is not null && scope.TryGetContainer(key, out var parent); key = parent.ParentKey)
        {
            parents.Insert(0, parent);
        }

        return new IdentifiedItem
        {
            Item = container.Item,
            Container = container,
            Containers = parents,
            ExistingItemId = container.ExistingItemId
        };
    }

    /// <inheritdoc />
    public void Dispose() => _dateLock.Dispose();

    private static void SetSeries(Episode episode, List<ContainerInfo> containers)
    {
        if (containers.Select(c => c.Item).OfType<Series>().FirstOrDefault() is { } series)
        {
            episode.SeriesId = series.Id;
            episode.SeriesName = series.Name;
        }

        if (containers.Select(c => c.Item).OfType<Season>().FirstOrDefault() is { } season)
        {
            episode.SeasonId = season.Id;
            episode.SeasonName = season.Name;
        }
    }

    private void SetDateLastMediaAdded(List<ContainerInfo> containers, DateTime dateCreated)
    {
        foreach (var folder in containers.Select(c => c.Item).OfType<Folder>().Where(f => f.SupportsDateLastMediaAdded))
        {
            // Files of the same series can be built at the same time. Most of them are not the newest one.
            if (!IsNewer(folder))
            {
                continue;
            }

            using (_dateLock.Write())
            {
                if (!(folder.DateLastMediaAdded >= dateCreated))
                {
                    folder.DateLastMediaAdded = dateCreated;
                }
            }
        }

        bool IsNewer(Folder folder)
        {
            using (_dateLock.Read())
            {
                return !(folder.DateLastMediaAdded >= dateCreated);
            }
        }
    }
}
