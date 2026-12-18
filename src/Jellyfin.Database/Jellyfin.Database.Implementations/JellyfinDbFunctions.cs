using System;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Jellyfin.Database.Implementations;

/// <summary>
/// Database functions for use in queries. Each has a default SQL translation that a database provider
/// can replace in <see cref="IJellyfinDatabaseProvider.OnModelCreating"/>.
/// </summary>
public static class JellyfinDbFunctions
{
    /// <summary>
    /// Gets the <see cref="MethodInfo"/> of <see cref="ILike"/>.
    /// </summary>
    public static MethodInfo ILikeMethod { get; } = typeof(JellyfinDbFunctions).GetMethod(nameof(ILike), [typeof(string), typeof(string)])!;

    /// <summary>
    /// Matches a value against a SQL <c>LIKE</c> pattern, ignoring case.
    /// </summary>
    /// <remarks>
    /// Translates to <c>LIKE</c> by default, which on SQLite ignores case for ASCII letters only.
    /// A provider whose <c>LIKE</c> is case sensitive should map it, e.g. to <c>ILIKE</c> on PostgreSQL.
    /// </remarks>
    /// <param name="matchExpression">The value to match.</param>
    /// <param name="pattern">The pattern, with <c>%</c> and <c>_</c> as wildcards.</param>
    /// <returns><c>true</c> if the value matches the pattern.</returns>
    public static bool ILike(string? matchExpression, string pattern)
        => throw new InvalidOperationException($"{nameof(JellyfinDbFunctions)}.{nameof(ILike)} can only be used in a database query.");

    /// <summary>
    /// Registers the default translation of every function the provider has not mapped itself.
    /// </summary>
    /// <param name="modelBuilder">The model builder, after the provider has configured it.</param>
    internal static void ApplyDefaultTranslations(ModelBuilder modelBuilder)
    {
        if (modelBuilder.Model.FindDbFunction(ILikeMethod) is null)
        {
            modelBuilder.HasDbFunction(ILikeMethod)
                .HasTranslation(args => new LikeExpression(args[0], args[1], null, null));
        }
    }
}
