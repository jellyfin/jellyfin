using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Remembers the queries that were sent to the database. Writes are not included.
/// </summary>
internal sealed class QueryCounter : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> _queries = new();

    /// <summary>
    /// Gets the queries since the last <see cref="Clear"/>.
    /// </summary>
    public IReadOnlyCollection<string> Queries => _queries;

    public void Clear() => _queries.Clear();

    /// <summary>
    /// Counts the same queries.
    /// </summary>
    /// <returns>The number by query.</returns>
    public Dictionary<string, int> CountByText() => _queries.CountBy(q => q).ToDictionary();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Add(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Add(command);
        return ValueTask.FromResult(result);
    }

    private void Add(DbCommand command)
    {
        if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
        {
            _queries.Enqueue(command.CommandText);
        }
    }
}
