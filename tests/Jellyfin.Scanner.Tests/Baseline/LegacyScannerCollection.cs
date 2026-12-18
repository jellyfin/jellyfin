using Xunit;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Keeps tests that use a <see cref="LegacyScannerHost"/> from running at the same time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class LegacyScannerCollection
{
    public const string Name = "Legacy scanner";
}
