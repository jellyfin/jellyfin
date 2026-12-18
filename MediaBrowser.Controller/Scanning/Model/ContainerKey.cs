using System;
using System.Linq;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Identifies a container (series, season, album, …) for the duration of a scan.
/// </summary>
/// <remarks>
/// Two keys are equal when their <see cref="Kind"/> and <see cref="Key"/> are equal (ordinal comparison).
/// Create keys through <see cref="FromPath"/>, <see cref="FromNames"/> or <see cref="FromParent"/> so that the key is normalized
/// the same way by every classifier.
/// </remarks>
public sealed record ContainerKey
{
    private const char NameSeparator = '\u001F';

    private ContainerKey(ContainerKind kind, string key)
    {
        Kind = kind;
        Key = key;
    }

    /// <summary>
    /// Gets the container kind.
    /// </summary>
    public ContainerKind Kind { get; }

    /// <summary>
    /// Gets the normalized key.
    /// </summary>
    public string Key { get; }

    /// <summary>
    /// Creates a key for a container defined by a folder, such as a series folder.
    /// Trailing directory separators are removed; case is kept because file systems may be case sensitive.
    /// </summary>
    /// <param name="kind">The container kind.</param>
    /// <param name="path">The container path.</param>
    /// <returns>The key.</returns>
    public static ContainerKey FromPath(ContainerKind kind, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new ContainerKey(kind, System.IO.Path.TrimEndingDirectorySeparator(path));
    }

    /// <summary>
    /// Creates a key for a container defined by names, such as album artist plus album.
    /// Each part is trimmed and upper-cased with the invariant culture.
    /// </summary>
    /// <param name="kind">The container kind.</param>
    /// <param name="parts">The name parts, outermost first.</param>
    /// <returns>The key.</returns>
    public static ContainerKey FromNames(ContainerKind kind, params string[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Length == 0)
        {
            throw new ArgumentException("At least one name part is required.", nameof(parts));
        }

        return new ContainerKey(kind, string.Join(NameSeparator, parts.Select(p => (p ?? string.Empty).Trim().ToUpperInvariant())));
    }

    /// <summary>
    /// Creates a key for a container that has no folder of its own, such as a season of a series whose episodes all lie
    /// in the series folder. The name is trimmed and upper-cased with the invariant culture, the parent key is kept as it is.
    /// </summary>
    /// <param name="kind">The container kind.</param>
    /// <param name="parent">The key of the container it belongs to.</param>
    /// <param name="name">The name, which can be empty for an unknown one.</param>
    /// <returns>The key.</returns>
    public static ContainerKey FromParent(ContainerKind kind, ContainerKey parent, string name)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(name);
        return new ContainerKey(kind, parent.Key + NameSeparator + name.Trim().ToUpperInvariant());
    }

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Key.Replace(NameSeparator, '|')}";
}
