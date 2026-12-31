#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System.Collections.Generic;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.FileScan;

/// <summary>
/// Violation: a Stage 1 type that takes a repository.
/// </summary>
public class RepositoryInjectingProvider
{
    private readonly IItemRepository _repository;

    public RepositoryInjectingProvider(IItemRepository repository)
    {
        _repository = repository;
    }

    public int Count() => _repository.GetItemList(new InternalItemsQuery()).Count;
}

/// <summary>
/// Violation: a Stage 1 type that fans out on its own.
/// </summary>
public static class ParallelForEachProvider
{
    public static void Walk(IEnumerable<string> paths)
    {
        Parallel.ForEach(paths, _ => { });
    }
}

/// <summary>
/// Violation: a Stage 1 type that asks the database what a file is.
/// </summary>
public static class StoredTypeProvider
{
    public static bool IsMovie(ILibraryManager libraryManager, string path) => libraryManager.FindByPath(path, isFolder: false) is Movie;
}

/// <summary>
/// Violation: a Stage 1 type that gets to know the type of the stored item in another way.
/// </summary>
public static class KnownItemProvider
{
    public static string GetType(KnownItem item) => item.Type;
}

/// <summary>
/// Violation: a Stage 1 type that depends on the type of the library.
/// </summary>
public static class LibraryTypeProvider
{
    public static bool IsMusic(LibraryScanRoot root) => root.CollectionType == CollectionType.music;
}
