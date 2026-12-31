#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Architecture.Violations.Aggregation;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Identification;

/// <summary>
/// Violation: a Stage 2 type that creates items, hidden inside a lambda.
/// </summary>
public class ItemCreatingClassifier
{
    private readonly ILibraryManager _libraryManager;

    public ItemCreatingClassifier(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public Action<BaseItem> GetCreator() => item => _libraryManager.CreateItem(item, null);
}

/// <summary>
/// Violation: a Stage 2 type that calls a get-or-create method.
/// </summary>
public class ByNameCreatingClassifier
{
    private readonly ILibraryManager _libraryManager;

    public ByNameCreatingClassifier(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public Guid GetGenreId(string name) => _libraryManager.GetGenre(name).Id;
}

/// <summary>
/// Violation: a Stage 2 type that calls a method that does not look like it creates an item.
/// </summary>
public static class ViewCreatingClassifier
{
    public static Guid GetViewId(ILibraryManager libraryManager, string name) => libraryManager.GetNamedView(name, CollectionType.movies, string.Empty).Id;
}

/// <summary>
/// Violation: a Stage 2 type that fans out with <see cref="Task.WhenAll(IEnumerable{Task})"/> inside an async method.
/// </summary>
public sealed class WhenAllClassifier
{
    public static async Task ClassifyAllAsync(IEnumerable<string> paths)
    {
        await Task.WhenAll(paths.Select(_ => Task.CompletedTask)).ConfigureAwait(false);
    }
}

/// <summary>
/// Violation: a Stage 2 type that uses a later stage.
/// </summary>
public static class LaterStageClassifier
{
    public static Task<int> ClassifyAsync(DbContextFactoryResolver resolver) => resolver.CountAsync();
}

/// <summary>
/// Violation: a Stage 2 type that makes the item itself.
/// </summary>
public static class CarrierCreatingClassifier
{
    public static BaseItem Classify(string path) => new Movie { Path = path };
}

/// <summary>
/// Violation: a Stage 2 type that asks an online provider.
/// </summary>
public static class OnlineClassifier
{
    public static Task<MetadataResult<Movie>> AskAsync(IRemoteMetadataProvider<Movie, MovieInfo> provider, MovieInfo info) => provider.GetMetadata(info, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 2 type that uses Stage 3 through its interface.
/// </summary>
public static class EnrichingClassifier
{
    public static bool CanEnrich(IMetadataEnricher enricher, IdentifiedItem item) => enricher.CanEnrich(item);
}
