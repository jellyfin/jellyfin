#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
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
