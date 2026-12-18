using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Pins what the legacy scanner makes of each fixture library, as the reference the new scanner has to match.
/// </summary>
[Collection(LegacyScannerCollection.Name)]
public sealed class LegacyScannerBaselineTests
{
    public static TheoryData<string> Libraries => new(FixtureLibrary.All.Select(l => l.Name));

    [Theory]
    [MemberData(nameof(Libraries))]
    public async Task Scan_FixtureLibrary_MatchesBaseline(string name)
    {
        var library = FixtureLibrary.All.Single(l => string.Equals(l.Name, name, StringComparison.Ordinal));
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var host = new LegacyScannerHost(library);

        await host.ScanAsync(cancellationToken);

        Assert.Empty(host.Errors);
        AssertMatches(library, host);

        // Scanning again without changes must not change anything.
        await host.ScanAsync(cancellationToken);

        Assert.Empty(host.Errors);
        AssertMatches(library, host);
    }

    private static void AssertMatches(FixtureLibrary library, LegacyScannerHost host)
    {
        var expected = string.Join('\n', library.ExpectedItems.Order(StringComparer.Ordinal));
        var actual = string.Join('\n', LibrarySnapshot.Create(host.LibraryManager, library));
        Assert.True(
            string.Equals(expected, actual, StringComparison.Ordinal),
            $"The scan of {library.Name} does not match its baseline.\n\nExpected:\n{expected}\n\nActual:\n{actual}");
    }
}
