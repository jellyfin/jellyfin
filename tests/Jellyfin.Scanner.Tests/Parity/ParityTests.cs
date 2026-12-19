using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellyfin.Scanner.Tests.Parity;

/// <summary>
/// Lets both scanners scan the same library, and compares everything they leave in the database.
/// </summary>
/// <remarks>
/// This decides whether the new scanner can replace the legacy one. What may be different, and why, is listed in
/// <see cref="AllowedDifferences"/>.
/// </remarks>
[Collection(LegacyScannerTests.Name)]
public class ParityTests
{
    public static TheoryData<string, ParityScenario> Scenarios
        => new(FixtureLibrary.All.SelectMany(l => Enum.GetValues<ParityScenario>().Select(s => (l.Name, s))));

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Scan_LeavesTheSameAsLegacyScanner(string libraryName, ParityScenario scenario)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);

        // Services are static, so one has to be gone before the next one starts.
        var differences = Compare(await RunLegacyScannerAsync(library, scenario), await RunNewScannerAsync(library, scenario));

        var unexpected = differences.Where(d => !AllowedDifferences.All.Any(a => a.Matches(d)));
        Assert.True(!unexpected.Any(), "Only one of the scanners (- legacy, + new) stores this:\n" + string.Join('\n', unexpected));
    }

    /// <summary>
    /// Nothing may stay on the list that is not true any more, because it would hide the next problem.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AllowedDifferences_AllExist()
    {
        var unseen = AllowedDifferences.All.ToList();
        foreach (var library in FixtureLibrary.All)
        {
            // Some only show in the first scan, others not before the second one.
            foreach (var scenario in new[] { ParityScenario.NewLibrary, ParityScenario.SecondScan })
            {
                var differences = Compare(await RunLegacyScannerAsync(library, scenario), await RunNewScannerAsync(library, scenario));
                unseen.RemoveAll(a => differences.Any(a.Matches));
            }
        }

        Assert.Empty(unseen.Select(a => a.Reason));
    }

    private static List<string> Compare(IReadOnlySet<string> legacy, IReadOnlySet<string> current)
        => legacy.Except(current).Select(l => "- " + l).Concat(current.Except(legacy).Select(l => "+ " + l)).OrderBy(l => l[2..], StringComparer.Ordinal).ToList();

    private static async Task<IReadOnlySet<string>> RunLegacyScannerAsync(FixtureLibrary library, ParityScenario scenario)
    {
        await using var host = new LegacyScannerHost(library);
        await RunAsync(library, scenario, host.FileSystem, () => host.ScanAsync(CancellationToken.None));
        Assert.Empty(host.Errors);

        await using var context = host.GetService<IDbContextFactory<JellyfinDbContext>>().CreateDbContext();
        return await DatabaseSnapshot.CreateAsync(context, library);
    }

    private static async Task<IReadOnlySet<string>> RunNewScannerAsync(FixtureLibrary library, ParityScenario scenario)
    {
        await using var host = await PersistenceHost.CreateAsync(library);
        await RunAsync(library, scenario, host.FileSystem, () => host.ScanAsync());

        await using var context = host.CreateDbContext();
        return await DatabaseSnapshot.CreateAsync(context, library);
    }

    private static async Task RunAsync(FixtureLibrary library, ParityScenario scenario, InMemoryFileSystem fileSystem, Func<Task> scan)
    {
        // Some of everything: media, metadata files, whole folders and parts of folders.
        var changedFiles = library.Files.Where((_, i) => i % 3 == 1).Select(library.GetFullPath).ToList();
        if (scenario == ParityScenario.AddedFiles)
        {
            changedFiles.ForEach(fileSystem.Remove);
        }

        await scan();
        switch (scenario)
        {
            case ParityScenario.NewLibrary:
                return;
            case ParityScenario.AddedFiles:
                changedFiles.ForEach(f => fileSystem.AddFile(f));
                break;
            case ParityScenario.RemovedFiles:
                changedFiles.ForEach(fileSystem.Remove);
                break;
        }

        await scan();
    }
}
