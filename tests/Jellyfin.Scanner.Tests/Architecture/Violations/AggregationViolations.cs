#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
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
