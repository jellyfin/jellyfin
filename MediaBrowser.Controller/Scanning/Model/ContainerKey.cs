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

    private ContainerKey(ContainerKind kind, string key, string name)
    {
        Kind = kind;
        Key = key;
        Name = name;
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
    /// Gets the folder the container is defined by, or <c>null</c> if it has none.
    /// </summary>
    public string? Path { get; private init; }

    /// <summary>
    /// Gets the container this one was named in, for keys created with <see cref="FromParent"/>.
    /// </summary>
    public ContainerKey? Parent { get; private init; }

    /// <summary>
    /// Gets the folder name, or the last name part as it is in <see cref="Key"/>.
    /// </summary>
    public string Name { get; }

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
        var folder = System.IO.Path.TrimEndingDirectorySeparator(path);
        return new ContainerKey(kind, folder, System.IO.Path.GetFileName(folder)) { Path = folder };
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

        var names = parts.Select(p => Normalize(p ?? string.Empty)).ToArray();
        return new ContainerKey(kind, string.Join(NameSeparator, names), names[^1]);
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
        var normalizedName = Normalize(name);
        return new ContainerKey(kind, parent.Key + NameSeparator + normalizedName, normalizedName) { Parent = parent };
    }

    /// <inheritdoc />
    public bool Equals(ContainerKey? other)
        => other is not null && Kind == other.Kind && string.Equals(Key, other.Key, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, Key.GetHashCode(StringComparison.Ordinal));

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Key.Replace(NameSeparator, '|')}";

    private static string Normalize(string name) => name.Trim().ToUpperInvariant();
}
