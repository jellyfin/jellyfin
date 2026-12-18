#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System.Collections.Generic;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;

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
/// Allowed: read-only manager access and plain sequential awaits.
/// </summary>
public class ReadOnlyProvider
{
    private readonly ILibraryManager _libraryManager;

    public ReadOnlyProvider(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public async Task<BaseItem?> FindAsync(string path)
    {
        await Task.Yield();
        return _libraryManager.FindByPath(path, isFolder: false);
    }
}
