using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Configuration;
using Jellyfin.Scanner.Enrichment.Ambiguity;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Identification.Extras;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Interception;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// <see cref="ScanMode.ScanAll"/>, <see cref="ScanMode.ScanChanged"/> and <see cref="ScanMode.ScanPaths"/>: runs Stage 1, Stage 2 and
/// Stage 2.5, one library after the other.
/// </summary>
/// <remarks>
/// A library is searched completely before the first item of it goes on. Only then is it known which files are gone, and so
/// which of the new ones were moved, and which items belong to a container.
/// </remarks>
internal sealed class FileSource : ISubtreeSource
{
    private const int MaxWaitingFiles = 1000;

    private readonly ScanLibraries _libraries;
    private readonly PathScopes _pathScopes;
    private readonly FileWalker _walker;
    private readonly ChangeDetector _changeDetector;
    private readonly ClassificationRunner _classifier;
    private readonly AmbiguityResolver _ambiguityResolver;
    private readonly ExtrasFolders _extrasFolders;
    private readonly IdentifiedItemBuilder _builder;
    private readonly OutdatedFolders _outdatedFolders;
    private readonly NeighbourWalker _neighbourWalker;
    private readonly MisplacedItems _misplacedItems;
    private readonly ChangedFolders _changedFolders;
    private readonly StoredItemReader _storedItems;
    private readonly LibraryStructures _structures;
    private readonly InterceptorChain<IFileScanInterceptor> _fileInterceptors;
    private readonly InterceptorChain<IIdentificationInterceptor> _identificationInterceptors;
    private readonly InterceptorChain<IAggregationInterceptor> _aggregationInterceptors;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IFileSystem _fileSystem;
    private readonly IFileComparer _files;
    private readonly ILogger<FileSource> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSource"/> class.
    /// </summary>
    /// <param name="libraries">The libraries.</param>
    /// <param name="pathScopes">Limits libraries to paths.</param>
    /// <param name="walker">Stage 1.</param>
    /// <param name="changeDetector">Compares the files with the database.</param>
    /// <param name="classifier">Stage 2.</param>
    /// <param name="ambiguityResolver">Decides about files that can be more than one thing.</param>
    /// <param name="extrasFolders">Knows which folders hold extras.</param>
    /// <param name="builder">Stage 2.5.</param>
    /// <param name="outdatedFolders">Finds containers whose own metadata changed.</param>
    /// <param name="neighbourWalker">Finds unchanged files that changes around them can affect.</param>
    /// <param name="misplacedItems">Tells whether they do.</param>
    /// <param name="changedFolders">Finds unchanged files whose folders can be something else now.</param>
    /// <param name="storedItems">Loads those containers.</param>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="fileInterceptors">The interceptors of Stage 1.</param>
    /// <param name="identificationInterceptors">The interceptors of Stage 2.</param>
    /// <param name="aggregationInterceptors">The interceptors of Stage 2.5.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="files">Tells which folders are there.</param>
    /// <param name="logger">The logger.</param>
    public FileSource(
        ScanLibraries libraries,
        PathScopes pathScopes,
        FileWalker walker,
        ChangeDetector changeDetector,
        ClassificationRunner classifier,
        AmbiguityResolver ambiguityResolver,
        ExtrasFolders extrasFolders,
        IdentifiedItemBuilder builder,
        OutdatedFolders outdatedFolders,
        NeighbourWalker neighbourWalker,
        MisplacedItems misplacedItems,
        ChangedFolders changedFolders,
        StoredItemReader storedItems,
        LibraryStructures structures,
        InterceptorChain<IFileScanInterceptor> fileInterceptors,
        InterceptorChain<IIdentificationInterceptor> identificationInterceptors,
        InterceptorChain<IAggregationInterceptor> aggregationInterceptors,
        IServerConfigurationManager configurationManager,
        IFileSystem fileSystem,
        IFileComparer files,
        ILogger<FileSource> logger)
    {
        _libraries = libraries;
        _pathScopes = pathScopes;
        _walker = walker;
        _changeDetector = changeDetector;
        _classifier = classifier;
        _ambiguityResolver = ambiguityResolver;
        _extrasFolders = extrasFolders;
        _builder = builder;
        _outdatedFolders = outdatedFolders;
        _neighbourWalker = neighbourWalker;
        _misplacedItems = misplacedItems;
        _changedFolders = changedFolders;
        _storedItems = storedItems;
        _structures = structures;
        _fileInterceptors = fileInterceptors;
        _identificationInterceptors = identificationInterceptors;
        _aggregationInterceptors = aggregationInterceptors;
        _configurationManager = configurationManager;
        _fileSystem = fileSystem;
        _files = files;
        _logger = logger;
    }

    /// <inheritdoc />
    public ScanTargets GetTargets(ScanRequest request) => new(_libraries.GetIds(request), []);

    /// <inheritdoc />
    public async IAsyncEnumerable<Subtree> ReadAsync(ScanRun run, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        var request = run.Request;
        IReadOnlyList<ScanLibrary> libraries;
        if (request.Mode == ScanMode.ScanPaths)
        {
            libraries = _libraries.Get(request.LibraryIds).Select(l => _pathScopes.Limit(l, request.RootPaths)).Where(l => l.Roots.Count > 0).ToList();
        }
        else
        {
            await _libraries.UpdateLibraryFolders(cancellationToken).ConfigureAwait(false);

            // A library that is only there because it has a folder of another one is only scanned in that folder. As always, one that is not
            // there can be on a drive that is offline.
            var folders = _libraries.GetFolders(request.LibraryIds).Where(f => _files.IsRootAccessible(f, run.DirectoryService)).ToList();
            libraries = _libraries.Get(request.LibraryIds)
                .Select(l => request.LibraryIds.Count == 0 || request.LibraryIds.Contains(l.Id) ? l : _pathScopes.LimitToFolders(l, folders))
                .Where(l => l.Roots.Count > 0)
                .ToList();
        }

        run.Progress.SetLibraries(libraries.Count);
        foreach (var library in libraries)
        {
            var (containers, items, removedFiles) = await SearchAsync(library, run, cancellationToken).ConfigureAwait(false);
            _structures.Release(run.Scope, library.Id);
            run.Progress.AddSearchedLibrary(containers.Count + items.Count);
            _logger.LogInformation(
                "Found {Items} new or changed items in {Containers} containers and {Removed} removed files in library {Library}",
                items.Count,
                containers.Count,
                removedFiles.GetAll().Count,
                library.Name);

            foreach (var subtree in Subtree.Create(library.Id, containers, items, removedFiles))
            {
                yield return subtree;
            }

            yield return new Subtree { LibraryId = library.Id, RemovedFiles = removedFiles, IsLastOfLibrary = true };
        }
    }

    private async Task<(List<ScanItem> Containers, List<ScanItem> Items, RemovedFiles Removed)> SearchAsync(ScanLibrary library, ScanRun run, CancellationToken cancellationToken)
    {
        var options = _configurationManager.GetScannerOptions();
        var contexts = library.Roots.Select(run.CreateContext).ToList();
        var items = new ConcurrentQueue<ScanItem>();
        var partsOfOthers = new ConcurrentQueue<(ScannedFile File, ScanContext Context)>();
        var siblings = contexts.ToDictionary(c => c, _ => new UnchangedSiblings());
        var removedFiles = new RemovedFiles();

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var files = Channel.CreateBounded<(ScannedFile File, ScanContext Context)>(MaxWaitingFiles);
        var searching = RunAsync(async () =>
        {
            await Parallel.ForEachAsync(
                contexts,
                CreateOptions(ScanStage.FileScan),
                async (context, token) =>
                {
                    await foreach (var found in _changeDetector.DetectAsync(_walker.WalkAsync(context, token), context, token).ConfigureAwait(false))
                    {
                        if (found.ChangeKind == FileChangeKind.Removed)
                        {
                            removedFiles.Add(found);
                            continue;
                        }

                        if (await _fileInterceptors.ChangeAsync(found, (i, f) => i.InterceptAsync(f, context, token), token).ConfigureAwait(false) is not { } file)
                        {
                            continue;
                        }

                        run.Progress.AddFile();
                        siblings[context].Add(file);
                        if (file.ChangeKind != FileChangeKind.Unchanged || file.NeedsRefresh)
                        {
                            await files.Writer.WriteAsync((file, context), token).ConfigureAwait(false);
                        }
                    }
                }).ConfigureAwait(false);
            files.Writer.Complete();
        });
        var identifying = RunAsync(async () => await Parallel.ForEachAsync(
            files.Reader.ReadAllAsync(cancellation.Token),
            CreateOptions(ScanStage.Identification),
            async (file, token) =>
            {
                if (await ClassifyAsync(file.File, file.Context, removedFiles, token).ConfigureAwait(false) is { } result)
                {
                    await AddAsync(result, file.Context, token).ConfigureAwait(false);
                }
                else
                {
                    partsOfOthers.Enqueue(file);
                }
            }).ConfigureAwait(false));
        await Task.WhenAll(searching, identifying).ConfigureAwait(false);

        // A version or a part is stored with the item it belongs to. If that one did not change, it was left out so far.
        var paths = partsOfOthers.Select(f => f.File.Path).ToHashSet(StringComparer.Ordinal);
        var foundPaths = items.Select(i => i.Source.Item.Path).ToHashSet(StringComparer.Ordinal);
        await Parallel.ForEachAsync(
            partsOfOthers.GroupBy(f => f.Context).SelectMany(g => siblings[g.Key].Get(g.Select(f => f.File.Path)).Select(f => (File: f, Context: g.Key))),
            CreateOptions(ScanStage.Identification),
            async (file, token) =>
            {
                if (!foundPaths.Contains(file.File.Path)
                    && await ClassifyAsync(file.File, file.Context, removedFiles, token).ConfigureAwait(false) is { Candidates: [{ } best, ..] } result
                    && best.Info.AlternateVersions.Concat(best.Info.AdditionalParts).Any(paths.Contains))
                {
                    await AddAsync(result, file.Context, token).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

        // An extra is left out until there is something it belongs to. A scan of a few folders does not come across it then.
        await Parallel.ForEachAsync(
            await WalkExtrasAsync().ConfigureAwait(false),
            CreateOptions(ScanStage.Identification),
            async (file, token) =>
            {
                if (await ClassifyAsync(file.File, file.Context, removedFiles, token).ConfigureAwait(false) is { } result)
                {
                    await AddAsync(result, file.Context, token).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);

        // What a file is can also depend on the number of files next to it.
        var neighbours = contexts.SelectMany(c => siblings[c].GetAll().Select(f => (File: f, Context: c))).ToList();
        foreach (var removed in removedFiles.GetAll().GroupBy(f => GetContext(f.Path, contexts)))
        {
            var remaining = await _neighbourWalker.WalkAsync(removed, removed.Key.Root, run, cancellationToken).ConfigureAwait(false);
            neighbours.AddRange(remaining.Select(f => (f, removed.Key)));
        }

        var unchanged = new ConcurrentQueue<IdentificationResult>();
        var misplacedFolders = new ConcurrentDictionary<ContainerKey, (ContainerInfo Folder, ScanContext Context)>();
        await UpdateMisplacedAsync(neighbours).ConfigureAwait(false);

        // And on what is in the folders above it, which a change further down can turn into something else.
        var outdatedIds = await _outdatedFolders.FindAsync(library.Id, contexts, cancellationToken).ConfigureAwait(false);
        var changedFolders = siblings.Values.SelectMany(s => s.ChangedFolders).Concat(removedFiles.GetAll().Select(f => Path.GetDirectoryName(f.Path)!)).ToList();
        var nearbyFiles = _changedFolders.GetNearbyFiles(changedFolders, outdatedIds, removedFiles.Contains, GetResults(), contexts);
        await UpdateMisplacedAsync(await WalkAsync(nearbyFiles).ConfigureAwait(false)).ConfigureAwait(false);
        await UpdateMisplacedAsync(await WalkAsync(_changedFolders.GetFilesOfChanged(GetResults(), contexts)).ConfigureAwait(false)).ConfigureAwait(false);

        var containers = GetContainers(items.SelectMany(i => i.Source.Containers.Select(c => (c, i.Context))).Concat(misplacedFolders.Values), run.Scope);
        for (var i = 0; i < containers.Count; i++)
        {
            containers[i] = new ScanItem(await InterceptAsync(containers[i].Source, containers[i].Context, cancellationToken).ConfigureAwait(false), containers[i].Context);
        }

        // A box set without media is a folder to the server, but the scan finds it as a file.
        var foundIds = containers.Select(c => c.Source.Item.Id).Concat(items.Select(i => i.Source.ExistingItemId).OfType<Guid>()).ToHashSet();
        containers.AddRange(_storedItems.Read(outdatedIds.Where(id => !foundIds.Contains(id)), i => GetContext(i.Path, contexts)).Containers);

        // A box set folder without media is found as a file. Once it has media, it is their container and not gone.
        removedFiles.Remove(containers.Select(c => c.Source.ExistingItemId).OfType<Guid>());
        return (containers, items.ToList(), removedFiles);

        async ValueTask AddAsync(IdentificationResult result, ScanContext context, CancellationToken token)
        {
            if (await BuildAsync(result, context, run, token).ConfigureAwait(false) is { } item)
            {
                run.Progress.AddIdentified();
                items.Enqueue(new ScanItem(item, context));
            }
        }

        List<IdentificationResult> GetResults() => items.Select(i => i.Source.Identification).OfType<IdentificationResult>().Concat(unchanged).ToList();

        async Task<List<(ScannedFile File, ScanContext Context)>> WalkAsync(IReadOnlyList<string> paths)
        {
            var result = new List<(ScannedFile File, ScanContext Context)>();
            foreach (var group in paths.GroupBy(p => GetContext(p, contexts)))
            {
                var found = await _neighbourWalker.WalkAsync(group, group.Key.Root, run, cancellationToken).ConfigureAwait(false);
                result.AddRange(found.Select(f => (f, group.Key)));
            }

            return result;
        }

        // Only those without an item. The others can have an owner that is not loaded.
        async Task<List<(ScannedFile File, ScanContext Context)>> WalkExtrasAsync()
        {
            var result = new List<(ScannedFile File, ScanContext Context)>();
            var knownPaths = items.Select(i => i.Source.Item.Path).ToHashSet(IdentityKey.PathComparer);
            foreach (var group in items.Where(i => i.Context.Root.StartPath is not null).GroupBy(i => i.Context))
            {
                var root = group.Key.Root;
                var folders = group
                    .SelectMany(i => GetNewFolders(i.Source))
                    .Distinct(IdentityKey.PathComparer)
                    .SelectMany(f => _extrasFolders.Find(f, group.Key))
                    .Where(f => !root.IsRecursive || !_fileSystem.ContainsSubPath(root.StartPath!, f))
                    .ToList();
                var files = await _neighbourWalker.WalkFoldersAsync(folders, root, run, cancellationToken).ConfigureAwait(false);
                foreach (var found in files.Where(f => f.KnownItemId is null && knownPaths.Add(f.Path)))
                {
                    if (await _fileInterceptors.ChangeAsync(found, (i, f) => i.InterceptAsync(f, group.Key, cancellationToken), cancellationToken).ConfigureAwait(false) is { } file)
                    {
                        run.Progress.AddFile();
                        result.Add((file, group.Key));
                    }
                }
            }

            return result;
        }

        async Task UpdateMisplacedAsync(IEnumerable<(ScannedFile File, ScanContext Context)> candidates)
        {
            foundPaths.UnionWith(items.Select(i => i.Source.Item.Path));
            await Parallel.ForEachAsync(
                candidates.Where(n => !foundPaths.Contains(n.File.Path)).DistinctBy(n => n.File.Path),
                CreateOptions(ScanStage.Identification),
                async (file, token) =>
                {
                    if (await ClassifyAsync(file.File, file.Context, removedFiles, token).ConfigureAwait(false) is not { } result)
                    {
                        return;
                    }

                    if (!_misplacedItems.IsMisplaced(result, removedFiles.Contains, file.Context))
                    {
                        unchanged.Enqueue(result);
                        if (await BuildMisplacedFolderAsync(result, file.Context, token).ConfigureAwait(false) is { } folder)
                        {
                            misplacedFolders.TryAdd(folder.Key, (folder, file.Context));
                        }
                    }
                    else if (await ClassifyAsync(file.File with { ChangeKind = FileChangeKind.Changed }, file.Context, removedFiles, token).ConfigureAwait(false) is { } changed)
                    {
                        // Only now it is worth to open the file, for example for the tags of a song.
                        await AddAsync(changed, file.Context, token).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
        }

        ParallelOptions CreateOptions(ScanStage stage) => new() { MaxDegreeOfParallelism = options.GetMaxDegreeOfParallelism(stage), CancellationToken = cancellation.Token };

        // If one side fails, the other one would wait for it forever.
        async Task RunAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    // Where extras of a new item or of a new container around it can be.
    private static IEnumerable<string> GetNewFolders(IdentifiedItem item)
    {
        if (item is { ExistingItemId: null, File: { } file })
        {
            yield return file.IsDirectory ? file.Path : Path.GetDirectoryName(file.Path)!;
        }

        foreach (var container in item.Containers.Where(c => c.IsNew && c.Key.Path is not null))
        {
            yield return container.Key.Path!;
        }
    }

    // With everything that they are in.
    private static List<ScanItem> GetContainers(IEnumerable<(ContainerInfo Container, ScanContext Context)> found, FileScanScope scope)
    {
        var containers = new Dictionary<ContainerKey, ScanItem>();
        foreach (var (innermost, context) in found)
        {
            for (var container = innermost; container is not null && !containers.ContainsKey(container.Key); container = GetParent(container))
            {
                containers[container.Key] = new ScanItem(IdentifiedItemBuilder.BuildContainer(container, scope), context);
            }
        }

        return containers.Values.ToList();

        ContainerInfo? GetParent(ContainerInfo container)
            => container.ParentKey is { } key && scope.TryGetContainer(key, out var parent) ? parent : null;
    }

    private ScanContext GetContext(string? path, List<ScanContext> contexts)
        => contexts.Find(c => !string.IsNullOrEmpty(path) && (_fileSystem.AreEqual(c.Root.Path, path) || _fileSystem.ContainsSubPath(c.Root.Path, path)))
            ?? contexts[0];

    private async ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, RemovedFiles removedFiles, CancellationToken cancellationToken)
    {
        try
        {
            var found = await _classifier.ClassifyAsync(file, context, cancellationToken).ConfigureAwait(false);
            if (found is { IsExcluded: true } && file.KnownItemId is not null)
            {
                // Not what it was taken for when it was alone in its folder.
                removedFiles.Add(file with { ChangeKind = FileChangeKind.Removed });
            }

            return found is { Candidates.Count: > 0 } result
                && await _identificationInterceptors.ChangeAsync(result, (i, r) => i.InterceptAsync(r, context, cancellationToken), cancellationToken).ConfigureAwait(false) is { Candidates.Count: > 0 } changed
                    ? changed
                    : null;
        }
#pragma warning disable CA1031 // One file must not stop the scan.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unable to identify {Path}, leaving it as it is", file.Path);
            return null;
        }
    }

    private async ValueTask<IdentifiedItem?> BuildAsync(IdentificationResult result, ScanContext context, ScanRun run, CancellationToken cancellationToken)
    {
        try
        {
            if (result.IsAmbiguous)
            {
                // This belongs to Stage 3, because it can search online, so it has to keep to its limit. It cannot wait for the rest of
                // that stage: what the file is decides which containers it is in.
                result = await run.EnrichmentLimit.RunAsync(
                    async () => await _ambiguityResolver.ResolveAsync(result, context, EnrichmentSettings.Create(context), cancellationToken).ConfigureAwait(false),
                    cancellationToken).ConfigureAwait(false);
            }

            return await _builder.BuildAsync(result, context, cancellationToken).ConfigureAwait(false) is { } item
                ? await InterceptAsync(item, context, cancellationToken).ConfigureAwait(false)
                : null;
        }
#pragma warning disable CA1031 // One file must not stop the scan.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unable to find out where {Path} belongs, leaving it as it is", result.File.Path);
            return null;
        }
    }

    private async ValueTask<ContainerInfo?> BuildMisplacedFolderAsync(IdentificationResult result, ScanContext context, CancellationToken cancellationToken)
    {
        try
        {
            return _misplacedItems.FindMisplacedFolder(result, context) is { } folder
                ? await context.Scope.GetOrAddContainerAsync(folder, result, context, cancellationToken).ConfigureAwait(false)
                : null;
        }
#pragma warning disable CA1031 // One folder must not stop the scan.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Unable to find out where the folder of {Path} belongs, leaving it as it is", result.File.Path);
            return null;
        }
    }

    private async ValueTask<IdentifiedItem> InterceptAsync(IdentifiedItem item, ScanContext context, CancellationToken cancellationToken)
        => await _aggregationInterceptors.ChangeAsync(item, async (i, v) => await i.InterceptAsync(v, context, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ?? item;
}
