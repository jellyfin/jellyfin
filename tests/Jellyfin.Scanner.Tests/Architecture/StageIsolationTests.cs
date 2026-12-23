using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Architecture.Violations.Aggregation;
using Jellyfin.Scanner.Tests.Architecture.Violations.Enrichment;
using Jellyfin.Scanner.Tests.Architecture.Violations.FileScan;
using Jellyfin.Scanner.Tests.Architecture.Violations.Identification;
using Jellyfin.Scanner.Tests.Architecture.Violations.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Providers.MediaInfo;
using Xunit;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// Enforces the stage boundaries of the scanner (execution plan, card C0.6).
/// </summary>
public class StageIsolationTests
{
    private const string ViolationsNamespace = "Jellyfin.Scanner.Tests.Architecture.Violations";

    private static readonly Type[] _scannerTypes = typeof(ScannerServiceCollectionExtensions).Assembly.GetTypes();

    private static readonly Type[] _violationTypes = typeof(StageIsolationTests).Assembly.GetTypes()
        .Where(t => t.Namespace?.StartsWith(ViolationsNamespace, StringComparison.Ordinal) == true)
        .ToArray();

    [Fact]
    public void IlReader_IsInitialized()
    {
        Assert.True(IlReferenceReader.IsInitialized());
    }

    [Fact]
    public void ScannerStages_DoNotAccessTheDatabase()
    {
        var rule = ScannerArchitectureRules.Create("Jellyfin.Scanner")[0];

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // A service that is new to these stages fails here until somebody has checked that it does not write.
    [Fact]
    public void ScannerStages_OnlyUseServicesThatCannotWrite()
    {
        var rule = ScannerArchitectureRules.Create("Jellyfin.Scanner")[4];

        Assert.Empty(rule.Check(_scannerTypes));
    }

    [Fact]
    public void ScannerStages_DoNotUseLaterStages()
    {
        Assert.All(ScannerArchitectureRules.CreateFolderOrder("Jellyfin.Scanner"), rule => Assert.Empty(rule.Check(_scannerTypes)));
    }

    // A new folder has to get a place in the order, or it could use everything.
    [Fact]
    public void FolderOrder_HasEveryFolder()
    {
        const string Root = "Jellyfin.Scanner.";
        var folders = _scannerTypes
            .Select(t => t.Namespace ?? string.Empty)
            .Where(n => n.StartsWith(Root, StringComparison.Ordinal))
            .Select(n => n[Root.Length..].Split('.')[0])
            .Distinct();

        Assert.Equal(ScannerArchitectureRules.FolderOrder.Order(StringComparer.Ordinal), folders.Order(StringComparer.Ordinal));
    }

    // Items can save themselves. The rules know these members by name, so every member that writes has to be in their list.
    [Fact]
    public void DatabaseRule_KnowsEveryMemberOfItemsThatWrites()
    {
        var unknown = typeof(BaseItem).Assembly.GetTypes()
            .Where(t => t.IsAssignableTo(typeof(BaseItem)))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => IlReferenceReader.GetReferences(GetBody(m)).OfType<MethodBase>().Any(IsWrite))
            .Where(m => !ScannerArchitectureRules.IsDatabaseAccess(m))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}");

        Assert.Empty(unknown);

        static bool IsWrite(MethodBase method)
            => ScannerArchitectureRules.IsItemWrite(method)
                || (method.DeclaringType == typeof(IUserDataManager) && method.Name.StartsWith("Save", StringComparison.Ordinal));

        static MethodBase GetBody(MethodInfo method)
            => method.GetCustomAttribute<StateMachineAttribute>()?.StateMachineType.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance) ?? method;
    }

    // It asks the stages for what is stored, and has them store what they find. There are two exceptions:
    // - LibraryScanner tells the database when scans start and end, so that it can prepare for many writes.
    // - ScanLibraries has the libraries themselves updated before the scan.
    [Fact]
    public void Orchestration_DoesNotAccessTheDatabase()
    {
        var rule = new ArchitectureRule("The orchestration never touches the database", ["Jellyfin.Scanner.Orchestration"], ScannerArchitectureRules.IsDatabaseAccess);

        var users = _scannerTypes.Where(t => rule.Check([t]).Any()).Select(t => t.Name).Order(StringComparer.Ordinal);

        Assert.Equal(["LibraryScanner", "ScanLibraries"], users);
    }

    // It passes on what Stage 3 returns. What that means for the database is up to Stage 4.
    [Fact]
    public void Orchestration_LeavesPlanningToStage4()
    {
        var rule = new ArchitectureRule("Only Stage 4 makes plans", ["Jellyfin.Scanner.Orchestration"], ScannerArchitectureRules.IsPlanning);

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // Stage 2 has told what the file is. Stage 2.5 only makes an item of it.
    [Fact]
    public void Aggregation_DoesNotIdentifyFiles()
    {
        var rule = new ArchitectureRule("Stage 2.5 does not look at extensions", ["Jellyfin.Scanner.Aggregation"], ScannerArchitectureRules.IsExtensionCheck);

        Assert.Empty(rule.Check(_scannerTypes));
        Assert.NotEmpty(new ArchitectureRule("Stage 2 does", ["Jellyfin.Scanner.Identification"], ScannerArchitectureRules.IsExtensionCheck).Check(_scannerTypes));
    }

    // Files are found in the same way in every library. What they are is up to Stage 2.
    [Fact]
    public void FileScan_DoesNotAskForTheTypeOfTheLibrary()
    {
        var rule = new ArchitectureRule("Stage 1 does not depend on the library type", ["Jellyfin.Scanner.FileScan"], ScannerArchitectureRules.IsLibraryType);

        Assert.Empty(rule.Check(_scannerTypes));
        Assert.NotEmpty(new ArchitectureRule("Stage 2 does", ["Jellyfin.Scanner.Identification"], ScannerArchitectureRules.IsLibraryType).Check(_scannerTypes));
    }

    // What a scan finds is only written by the executor. The others are not about that:
    // - ScanLibraries has the libraries themselves updated before the scan.
    // - CollectionAggregator leaves collections to the collection manager.
    // - MetadataSaveQueue sets the date of items after it wrote their metadata files.
    // - The jobs of Stage 5 store their own results, or refresh the item when they are done.
    [Fact]
    public void OnlyTheExecutor_WritesItems()
    {
        var rule = new ArchitectureRule("Only the executor writes items", ["Jellyfin.Scanner"], ScannerArchitectureRules.IsItemWrite);

        var writers = _scannerTypes
            .Where(t => t != typeof(PersistenceExecutor) && rule.Check([t]).Any())
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["AudioNormalizationHandler", "CollectionAggregator", "MetadataSaveQueue", "ScanLibraries", "SubtitlesHandler"], writers);
    }

    // Stage 3 calls these classes, which are in another project. What they find goes to the sink that Stage 3 passes to them.
    [Fact]
    public void MediaProbing_DoesNotAccessTheDatabase()
    {
        var probing = typeof(ProbeProvider);
        var rule = new ArchitectureRule("Probing never touches the database", [probing.Namespace!], ScannerArchitectureRules.IsDatabaseAccess);

        Assert.Empty(rule.Check(probing.Assembly.GetTypes()));
    }

    [Fact]
    public void ScannerStages_DoNotStartTheirOwnParallelWork()
    {
        var rule = ScannerArchitectureRules.Create("Jellyfin.Scanner")[1];

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // How much a stage does at once is up to the orchestration. The limit of a provider is different: it is configured for all scans
    // together, and the throttle only waits for it.
    [Fact]
    public void ScannerStages_DoNotHaveTheirOwnLimits()
    {
        var rule = new ArchitectureRule(
            "Stages do not limit parallel work",
            ScannerArchitectureRules.SequentialStages.Select(s => "Jellyfin.Scanner." + s).ToList(),
            target => target is Type type && type == typeof(SemaphoreSlim));

        var users = _scannerTypes.Where(t => rule.Check([t]).Any()).Select(t => t.Name);

        Assert.Equal(["ProviderThrottle"], users);
    }

    [Fact]
    public void ScannerStages_DoNotCreateIds()
    {
        var rule = ScannerArchitectureRules.Create("Jellyfin.Scanner")[2];

        Assert.Empty(rule.Check(_scannerTypes));
    }

    [Fact]
    public void ScannerStages_DoNotIdentifyItemsByEquality()
    {
        var rule = ScannerArchitectureRules.Create("Jellyfin.Scanner")[3];

        Assert.Empty(rule.Check(_scannerTypes));
    }

    [Theory]
    [InlineData(typeof(RepositoryInjectingProvider), "IItemRepository")]
    [InlineData(typeof(ItemCreatingClassifier), "ILibraryManager.CreateItem")]
    [InlineData(typeof(ByNameCreatingClassifier), "ILibraryManager.GetGenre")]
    [InlineData(typeof(DbContextFactoryResolver), "IDbContextFactory")]
    [InlineData(typeof(ItemSavingEnricher), "BaseItem.UpdateToRepositoryAsync")]
    [InlineData(typeof(QueueRefreshingEnricher), "IProviderManager.QueueRefresh")]
    [InlineData(typeof(ChildAddingEnricher), "Folder.AddChild")]
    public void DatabaseRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Create(ViolationsNamespace)[0];

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(WhenAllClassifier), "Task.WhenAll")]
    [InlineData(typeof(ParallelForEachProvider), "System.Threading.Tasks.Parallel")]
    [InlineData(typeof(ChannelEnricher), "System.Threading.Channels")]
    [InlineData(typeof(TaskRunPlanner), "Task.Run")]
    [InlineData(typeof(TaskCollectingEnricher), "Enumerable.Select")]
    public void ParallelismRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Create(ViolationsNamespace)[1];

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(IdHashingResolver), "ILibraryManager.GetNewItemId")]
    [InlineData(typeof(IdCreatingPlanner), "Guid.NewGuid")]
    public void IdRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Create(ViolationsNamespace)[2];

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(ItemComparingPlanner), "Enumerable.Except")]
    [InlineData(typeof(ItemKeyedPlanner), "Enumerable.ToDictionary")]
    [InlineData(typeof(ItemListSearchingPlanner), "Contains")]
    public void EqualityRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Create(ViolationsNamespace)[3];

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(ChapterSavingEnricher), "IChapterManager")]
    [InlineData(typeof(UserDataSavingEnricher), "IUserDataManager")]
    [InlineData(typeof(PlaylistChangingEnricher), "IPlaylistManager")]
    [InlineData(typeof(CollectionChangingEnricher), "ICollectionManager")]
    [InlineData(typeof(SubtitleDownloadingEnricher), "ISubtitleManager")]
    [InlineData(typeof(ItemRefreshingEnricher), "IItemRefresher")]
    [InlineData(typeof(ScanStartingEnricher), "ILibraryScanner")]
    [InlineData(typeof(ExternalDataDeletingEnricher), "IExternalDataManager")]
    [InlineData(typeof(PlanExecutingEnricher), "IPersistencePlanner")]
    [InlineData(typeof(PlanExecutingEnricher), "IPersistenceExecutor")]
    [InlineData(typeof(ViewCreatingClassifier), "ILibraryManager.GetNamedView")]
    public void ServiceRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Create(ViolationsNamespace)[4];

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void FolderOrderRule_DetectsViolation()
    {
        var rules = ScannerArchitectureRules.CreateFolderOrder(ViolationsNamespace);

        var violations = rules.SelectMany(r => r.Check([typeof(LaterStageClassifier)])).ToList();

        Assert.Contains(violations, v => v.Contains("Identification does not use", StringComparison.Ordinal) && v.Contains(nameof(DbContextFactoryResolver), StringComparison.Ordinal));
    }

    [Fact]
    public void Rules_AllowReadOnlyAccessAndSequentialAwaits()
    {
        var rules = ScannerArchitectureRules.Create(ViolationsNamespace);

        Assert.All(rules, rule => Assert.Empty(rule.Check([typeof(ReadOnlyProvider)])));
    }

    [Fact]
    public void Rules_DoNotApplyOutsideStageNamespaces()
    {
        var rules = ScannerArchitectureRules.Create(ViolationsNamespace + ".FileScan");

        Assert.All(rules, rule => Assert.Empty(rule.Check([typeof(ItemSavingEnricher), typeof(WhenAllClassifier)])));
    }

    [Fact]
    public void Rules_CoverEveryViolationFixture()
    {
        var rules = ScannerArchitectureRules.Create(ViolationsNamespace);
        var clean = new[] { typeof(ReadOnlyProvider) };

        var undetected = _violationTypes
            .Where(t => !t.IsNested && !clean.Contains(t))
            .Where(t => rules.All(r => !r.Check([t]).Any()))
            .Select(t => t.FullName)
            .ToList();

        Assert.Empty(undetected);
    }
}
