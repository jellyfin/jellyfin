#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Aggregation;

/// <summary>
/// Violation: a Stage 2.5 type that opens a database context.
/// </summary>
public class DbContextFactoryResolver
{
    private readonly IDbContextFactory<JellyfinDbContext> _factory;

    public DbContextFactoryResolver(IDbContextFactory<JellyfinDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<int> CountAsync()
    {
        var context = await _factory.CreateDbContextAsync().ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.BaseItems.CountAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Violation: a Stage 2.5 type that works out an ID from the path.
/// </summary>
public class IdHashingResolver
{
    private readonly ILibraryManager _libraryManager;

    public IdHashingResolver(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public Guid GetId(string path) => _libraryManager.GetNewItemId(path, typeof(Folder));
}

/// <summary>
/// Violation: a Stage 2.5 type that asks an online provider.
/// </summary>
public static class OnlineResolver
{
    public static Task<MetadataResult<Movie>> AskAsync(IRemoteMetadataProvider<Movie, MovieInfo> provider, MovieInfo info) => provider.GetMetadata(info, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 2.5 type that works out itself which episode a file is.
/// </summary>
public static class EpisodeParsingResolver
{
    public static int? GetNumber(NamingOptions options, string path) => new EpisodePathParser(options).Parse(path, false).EpisodeNumber;
}

/// <summary>
/// Allowed: read-only manager access and plain sequential awaits.
/// </summary>
public class ReadOnlyResolver
{
    private readonly ILibraryManager _libraryManager;

    public ReadOnlyResolver(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public async Task<IReadOnlyList<BaseItem>> FindAsync(InternalItemsQuery query)
    {
        await Task.Yield();
        return _libraryManager.GetItemList(query);
    }
}
