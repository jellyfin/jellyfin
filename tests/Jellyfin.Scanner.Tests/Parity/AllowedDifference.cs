using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Scanner.Tests.Parity;

/// <summary>
/// Something that the new scanner stores in another way than the legacy one.
/// </summary>
/// <param name="Reason">Why that is fine.</param>
/// <param name="Patterns">Regular expressions for the lines, which start with "- " if only the legacy scanner stores them and with "+ " if only the new one does.</param>
internal sealed record AllowedDifference(string Reason, params string[] Patterns)
{
    /// <summary>
    /// Checks whether this is about a line.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns><c>true</c> if the line is allowed.</returns>
    public bool Matches(string line) => Patterns.Any(p => Regex.IsMatch(line, p));
}
