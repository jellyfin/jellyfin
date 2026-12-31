using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// A rule that forbids some references from the types in some namespaces.
/// </summary>
internal sealed class ArchitectureRule
{
    private readonly IReadOnlyList<string> _namespaces;
    private readonly Func<MemberInfo, bool> _isForbidden;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArchitectureRule"/> class.
    /// </summary>
    /// <param name="name">The rule name, shown in failures.</param>
    /// <param name="namespaces">The namespaces (including their sub-namespaces) the rule applies to.</param>
    /// <param name="isForbidden">Returns <c>true</c> for a forbidden type or member.</param>
    public ArchitectureRule(string name, IReadOnlyList<string> namespaces, Func<MemberInfo, bool> isForbidden)
    {
        Name = name;
        _namespaces = namespaces;
        _isForbidden = isForbidden;
    }

    /// <summary>
    /// Gets the rule name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Checks whether the rule applies to a type.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns><c>true</c> if the type lives in one of the rule's namespaces.</returns>
    public bool AppliesTo(Type type)
    {
        var ns = type.Namespace ?? string.Empty;
        return _namespaces.Any(n => ns.Equals(n, StringComparison.Ordinal) || ns.StartsWith(n + ".", StringComparison.Ordinal));
    }

    /// <summary>
    /// Checks the given top-level types against the rule.
    /// </summary>
    /// <param name="types">The types to check.</param>
    /// <returns>A description of every violation.</returns>
    public IEnumerable<string> Check(IEnumerable<Type> types)
        => types
            .Where(t => !t.IsNested && AppliesTo(t))
            .SelectMany(DependencyCollector.GetReferences)
            .Where(r => _isForbidden(r.Target))
            .Select(r => $"[{Name}] {r.Source.FullName} uses {Describe(r.Target)} ({r.Via})")
            .Distinct();

    private static string Describe(MemberInfo member)
        => member is Type type ? type.FullName ?? type.Name : $"{member.DeclaringType?.FullName}.{member.Name}";
}
