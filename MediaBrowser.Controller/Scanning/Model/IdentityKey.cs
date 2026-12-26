using System;
using System.Globalization;
using System.IO;
using MediaBrowser.Controller.Entities.TV;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Something that identifies an item, such as its path or a provider ID, in a form that can be compared directly.
/// </summary>
/// <remarks>
/// How something is compared is up to the method that creates the key, so everything that works on equal or sorted values follows
/// the same rules: <c>==</c>, dictionaries, <c>Distinct</c>, <c>Order</c> and so on. All comparisons are ordinal, and
/// <see cref="CompareTo"/> returns 0 exactly for equal keys.
/// </remarks>
public sealed record IdentityKey : IComparable<IdentityKey>
{
    private const char Separator = '\u001F';

    private IdentityKey(string kind, string value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>
    /// Gets how paths are compared: ignoring the case where the operating system does.
    /// </summary>
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Gets what the key is made of. Keys of different kinds are never equal.
    /// </summary>
    public string Kind { get; }

    /// <summary>
    /// Gets the normalized value.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Checks whether a key comes before another one.
    /// </summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool operator <(IdentityKey? left, IdentityKey? right) => Compare(left, right) < 0;

    /// <summary>
    /// Checks whether a key comes before another one or is equal to it.
    /// </summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool operator <=(IdentityKey? left, IdentityKey? right) => Compare(left, right) <= 0;

    /// <summary>
    /// Checks whether a key comes after another one.
    /// </summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool operator >(IdentityKey? left, IdentityKey? right) => Compare(left, right) > 0;

    /// <summary>
    /// Checks whether a key comes after another one or is equal to it.
    /// </summary>
    /// <param name="left">A key.</param>
    /// <param name="right">Another key.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool operator >=(IdentityKey? left, IdentityKey? right) => Compare(left, right) >= 0;

    /// <summary>
    /// Creates the key of a path. Trailing directory separators do not matter, and the case only where the operating system says so.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The key.</returns>
    public static IdentityKey FromPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new IdentityKey("Path", NormalizePath(Path.TrimEndingDirectorySeparator(path)));
    }

    /// <summary>
    /// Creates the key of a name. Neither the case nor surrounding whitespace matter, but accents and punctuation do.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The key.</returns>
    public static IdentityKey FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new IdentityKey("Name", NormalizeName(name));
    }

    /// <summary>
    /// Creates the key of a provider ID, whichever item it is about.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="id">The ID.</param>
    /// <returns>The key.</returns>
    public static IdentityKey FromProviderId(string provider, string id) => Create("ProviderId", NormalizeName(provider), NormalizeName(id));

    /// <summary>
    /// Creates the key of a provider ID of an item. That of an episode also has its number, because in some metadata files all
    /// episodes have the ID of the series.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="provider">The provider.</param>
    /// <param name="id">The ID.</param>
    /// <returns>The key.</returns>
    public static IdentityKey FromProviderId(ItemIdentity item, string provider, string id)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Type == typeof(Episode).FullName
            ? Create("ProviderId", NormalizeName(provider), NormalizeName(id), ToString(item.ParentIndexNumber), ToString(item.IndexNumber))
            : FromProviderId(provider, id);
    }

    /// <summary>
    /// Creates the key of a file, whichever folder it is in.
    /// </summary>
    /// <param name="path">The path, of which only the file name is used.</param>
    /// <param name="size">The size in bytes.</param>
    /// <returns>The key.</returns>
    public static IdentityKey FromFile(string path, long size) => Create("File", ToString(size), NormalizePath(Path.GetFileName(path)));

    /// <summary>
    /// Creates a key of any other kind. The values are compared as they are, so whatever does not matter has to be removed first.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <param name="values">What identifies the item, all of it together.</param>
    /// <returns>The key.</returns>
    public static IdentityKey Create(string kind, params string?[] values)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(values);
        return new IdentityKey(kind, string.Join(Separator, values));
    }

    /// <inheritdoc />
    public int CompareTo(IdentityKey? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byKind = string.CompareOrdinal(Kind, other.Kind);
        return byKind != 0 ? byKind : string.CompareOrdinal(Value, other.Value);
    }

    /// <inheritdoc />
    public bool Equals(IdentityKey? other)
        => other is not null && string.Equals(Kind, other.Kind, StringComparison.Ordinal) && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind.GetHashCode(StringComparison.Ordinal), Value.GetHashCode(StringComparison.Ordinal));

    /// <inheritdoc />
    public override string ToString() => $"{Kind}:{Value.Replace(Separator, '|')}";

    /// <summary>
    /// Creates the key of a path that an item does not have to have.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The key, or <c>null</c> if there is no path. That comes before all keys.</returns>
    internal static IdentityKey? FromOptionalPath(string? path) => string.IsNullOrEmpty(path) ? null : FromPath(path);

    private static int Compare(IdentityKey? left, IdentityKey? right) => left is null ? (right is null ? 0 : -1) : left.CompareTo(right);

    private static string NormalizePath(string path) => ReferenceEquals(PathComparer, StringComparer.Ordinal) ? path : path.ToUpperInvariant();

    private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

    private static string? ToString(long? number) => number?.ToString(CultureInfo.InvariantCulture);
}
