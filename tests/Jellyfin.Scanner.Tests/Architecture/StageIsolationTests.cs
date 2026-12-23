using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Jellyfin.Scanner.Tests.Architecture.Violations.Aggregation;
using Jellyfin.Scanner.Tests.Architecture.Violations.Enrichment;
using Jellyfin.Scanner.Tests.Architecture.Violations.FileScan;
using Jellyfin.Scanner.Tests.Architecture.Violations.Identification;
using Jellyfin.Scanner.Tests.Architecture.Violations.Orchestration;
using Jellyfin.Scanner.Tests.Architecture.Violations.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Providers.Manager;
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
        var rule = ScannerArchitectureRules.Database("Jellyfin.Scanner");

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // A service that is new to a folder fails here until somebody has checked that the folder needs it for its own work.
    [Fact]
    public void ScannerFolders_OnlyUseTheirServices()
    {
        Assert.All(ScannerArchitectureRules.Services("Jellyfin.Scanner"), rule => Assert.Empty(rule.Check(_scannerTypes)));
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
            .Where(m => IlReferenceReader.GetReferences(GetBody(m)).OfType<MethodBase>().Any(ScannerArchitectureRules.IsItemWrite))
            .Where(m => !ScannerArchitectureRules.IsDatabaseAccess(m))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}");

        Assert.Empty(unknown);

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

        Assert.Equal(["LibraryScanner", "ScanLibraries"], GetUsers(rule));
    }

    // It passes on what Stage 3 returns. What that means for the database is up to Stage 4.
    [Fact]
    public void Orchestration_LeavesPlanningToStage4()
    {
        var rule = ScannerArchitectureRules.Planning("Jellyfin.Scanner");

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // Stage 2 has told what a file is, and passes that on in its result. These three do something else:
    // - FolderCheck looks at the files around one that can be a movie or an episode. The proposal leaves such conflicts to Stage 3.
    // - SeasonContainerResolver and SeriesContainerResolver read the names of folders, which are no files of a scan.
    [Fact]
    public void OnlyStage2_IdentifiesFiles()
    {
        var rule = ScannerArchitectureRules.FileIdentification("Jellyfin.Scanner");

        Assert.Equal(["FolderCheck", "SeasonContainerResolver", "SeriesContainerResolver"], GetUsers(rule));
        Assert.NotEmpty(new ArchitectureRule("Stage 2 does", ["Jellyfin.Scanner.Identification"], ScannerArchitectureRules.IsFileIdentification).Check(_scannerTypes));
    }

    // A stage that works something out again can come to another result, or forget some of the files. These two settle whether a file is a
    // movie or an episode, see above.
    [Fact]
    public void LaterStages_TakeOverWhatStage2FoundOut()
    {
        var rule = ScannerArchitectureRules.IdentificationHelpers("Jellyfin.Scanner");

        Assert.Equal(["FolderCheck", "NameCheck"], GetUsers(rule));
    }

    // Files are found in the same way in every library. What they are is up to Stage 2, also if they are stored already.
    [Fact]
    public void FileScan_DoesNotKnowTheKindOfMedia()
    {
        var rule = ScannerArchitectureRules.MediaTypes("Jellyfin.Scanner");

        Assert.Empty(rule.Check(_scannerTypes));
        Assert.NotEmpty(new ArchitectureRule("Stage 2 does", ["Jellyfin.Scanner.Identification"], ScannerArchitectureRules.IsMediaType).Check(_scannerTypes));
    }

    // Stage 2.5 does that. The adapter makes a folder that only has a path, because ignore rules of plugins expect one.
    [Fact]
    public void FirstStages_DoNotCreateItems()
    {
        var rule = ScannerArchitectureRules.ItemCreation("Jellyfin.Scanner");

        Assert.Equal(["LegacyIgnoreRuleAdapter"], GetUsers(rule));
    }

    // See the folder Threading for what to use instead.
    [Fact]
    public void Scanner_HasNoPlainLocks()
    {
        var rule = ScannerArchitectureRules.Locks("Jellyfin.Scanner");

        Assert.Empty(rule.Check(_scannerTypes));
    }

    // Everybody can see and save what is in the cache. Before that, a scan can only share its items with itself:
    // - EnrichmentRunner and PlanWriter do it for the entities, providers and plugins they call.
    // - UserDataKeyReader does it because the keys of an episode contain those of its series.
    [Fact]
    public void OnlySavedItems_GetIntoTheCache()
    {
        Assert.Equal(["LibraryEventPublisher"], GetUsers(ScannerArchitectureRules.ItemCache("Jellyfin.Scanner")));
        Assert.Equal(["EnrichmentRunner", "PlanWriter"], GetUsers(ScannerArchitectureRules.ItemSharing("Jellyfin.Scanner")));
    }

    // What a scan finds is only written by the executor. The others are not about that:
    // - ScanLibraries has the libraries themselves updated before the scan.
    // - CollectionAggregator leaves collections to the collection manager.
    // - MetadataSaveQueue sets the date of items after it wrote their metadata files.
    // - JobStore has a table of its own for the jobs of Stage 5.
    // - The jobs of Stage 5 store their own results, or refresh the item when they are done.
    [Fact]
    public void OnlyTheExecutor_WritesItems()
    {
        var rule = ScannerArchitectureRules.ItemWrites("Jellyfin.Scanner");

        Assert.Equal(
            ["AudioNormalizationHandler", "CollectionAggregator", "JobStore", "MetadataSaveQueue", "PersistenceExecutor", "ScanLibraries", "SubtitlesHandler"],
            GetUsers(rule));
    }

    // Stage 3 gets its merge rules and images from classes in another project, so they have to keep to its rules. The manager saves
    // images with the last one.
    [Fact]
    public void MetadataMerging_DoesNotAccessTheDatabase()
    {
        var merging = typeof(ItemImageProvider);
        var enrichment = new ArchitectureRule(string.Empty, ["Jellyfin.Scanner.Enrichment"], _ => false);
        var used = _scannerTypes
            .Where(enrichment.AppliesTo)
            .SelectMany(DependencyCollector.GetReferences)
            .Select(r => r.Target as Type ?? r.Target.DeclaringType)
            .OfType<Type>()
            .Where(t => t.Assembly == merging.Assembly && t.Namespace == merging.Namespace)
            .Select(t => t.IsGenericType ? t.GetGenericTypeDefinition() : t)
            .Append(typeof(ImageSaver))
            .ToHashSet();
        var rule = new ArchitectureRule("Merging never touches the database", [merging.Namespace!], IsAnyWrite);

        Assert.Superset(new HashSet<Type> { merging, typeof(MetadataMerger<,>), typeof(ChildMetadata) }, used);
        Assert.Empty(rule.Check(used));
    }

    // Stage 3 calls these classes, which are in another project. What they find goes to the sink that Stage 3 passes to them.
    [Fact]
    public void MediaProbing_DoesNotAccessTheDatabase()
    {
        var probing = typeof(ProbeProvider);
        var rule = new ArchitectureRule("Probing never touches the database", [probing.Namespace!], IsAnyWrite);

        Assert.Empty(rule.Check(probing.Assembly.GetTypes()));
    }

    [Fact]
    public void ScannerStages_DoNotStartTheirOwnParallelWork()
    {
        var rule = ScannerArchitectureRules.Parallelism("Jellyfin.Scanner");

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

        Assert.Equal(["ProviderThrottle"], GetUsers(rule));
    }

    [Fact]
    public void ScannerStages_DoNotCreateIds()
    {
        var rule = ScannerArchitectureRules.Ids("Jellyfin.Scanner");

        Assert.Empty(rule.Check(_scannerTypes));
    }

    [Fact]
    public void ScannerStages_DoNotIdentifyItemsByEquality()
    {
        var rule = ScannerArchitectureRules.ItemEquality("Jellyfin.Scanner");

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
        var rule = ScannerArchitectureRules.Database(ViolationsNamespace);

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(WhenAllClassifier), "Task.WhenAll")]
    [InlineData(typeof(ParallelForEachProvider), "System.Threading.Tasks.Parallel")]
    [InlineData(typeof(ChannelEnricher), "System.Threading.Channels")]
    [InlineData(typeof(TaskRunPlanner), "Task.Run")]
    [InlineData(typeof(TaskCollectingEnricher), "Enumerable.Select")]
    [InlineData(typeof(TaskStartingEnricher), "Task.Start")]
    public void ParallelismRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Parallelism(ViolationsNamespace);

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(IdHashingResolver), "ILibraryManager.GetNewItemId")]
    [InlineData(typeof(IdCreatingPlanner), "Guid.NewGuid")]
    public void IdRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.Ids(ViolationsNamespace);

        var violations = rule.Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void ItemCacheRules_DetectViolations()
    {
        Assert.Contains("ILibraryManager.RegisterItem", Assert.Single(ScannerArchitectureRules.ItemCache(ViolationsNamespace).Check([typeof(ParentCachingEnricher)])), StringComparison.Ordinal);
        Assert.Contains("FileScanScope.Connect", Assert.Single(ScannerArchitectureRules.ItemSharing(ViolationsNamespace).Check([typeof(ItemSharingEnricher)])), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(ItemComparingPlanner), "Enumerable.Except")]
    [InlineData(typeof(ItemKeyedPlanner), "Enumerable.ToDictionary")]
    [InlineData(typeof(ItemListSearchingPlanner), "Contains")]
    public void EqualityRule_DetectsViolation(Type violatingType, string expected)
    {
        var rule = ScannerArchitectureRules.ItemEquality(ViolationsNamespace);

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
    [InlineData(typeof(ScheduledTaskEnricher), "SubtitleScheduledTask")]
    [InlineData(typeof(ViewCreatingClassifier), "ILibraryManager.GetNamedView")]
    [InlineData(typeof(StoredTypeProvider), "ILibraryManager")]
    [InlineData(typeof(OnlineClassifier), "IRemoteMetadataProvider")]
    [InlineData(typeof(EnrichingClassifier), "IMetadataEnricher")]
    [InlineData(typeof(OnlineResolver), "IRemoteMetadataProvider")]
    [InlineData(typeof(OnlinePlanner), "IRemoteMetadataProvider")]
    [InlineData(typeof(ScanStartingPlanner), "ILibraryScanner")]
    [InlineData(typeof(StreamSavingPlanner), "IMediaStreamRepository")]
    [InlineData(typeof(TableWritingPlanner), "IDbContextFactory")]
    [InlineData(typeof(OnlinePipeline), "IRemoteMetadataProvider")]
    [InlineData(typeof(UserDataSavingPipeline), "IUserDataManager")]
    [InlineData(typeof(ItemUpdatingPipeline), "ILibraryManager.UpdateItemAsync")]
    public void ServiceRule_DetectsViolation(Type violatingType, string expected)
    {
        var violations = ScannerArchitectureRules.Services(ViolationsNamespace).SelectMany(r => r.Check([violatingType])).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(PeopleSavingPlanner), "IPeopleRepository.UpdatePeople")]
    [InlineData(typeof(StreamSavingPlanner), "IMediaStreamRepository.SaveMediaStreams")]
    [InlineData(typeof(TableWritingPlanner), "IDbContextFactory")]
    [InlineData(typeof(ChapterSavingEnricher), "IChapterManager.SaveChapters")]
    [InlineData(typeof(UserDataSavingPipeline), "IUserDataManager.SaveUserData")]
    public void WriteRule_DetectsViolation(Type violatingType, string expected)
    {
        var violations = ScannerArchitectureRules.ItemWrites(ViolationsNamespace).Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(EpisodeParsingResolver), "EpisodePathParser")]
    [InlineData(typeof(ExtensionCheckingPipeline), "Path.GetExtension")]
    public void IdentificationRule_DetectsViolation(Type violatingType, string expected)
    {
        var violations = ScannerArchitectureRules.FileIdentification(ViolationsNamespace).Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void IdentificationHelperRule_DetectsViolation()
    {
        var violations = ScannerArchitectureRules.IdentificationHelpers(ViolationsNamespace).Check([typeof(IdentifyingEnricher)]).ToList();

        Assert.Contains(violations, v => v.Contains(nameof(CarrierCreatingClassifier), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(KnownItemProvider), "KnownItem")]
    [InlineData(typeof(LibraryTypeProvider), "LibraryScanRoot.get_CollectionType")]
    public void MediaTypeRule_DetectsViolation(Type violatingType, string expected)
    {
        var violations = ScannerArchitectureRules.MediaTypes(ViolationsNamespace).Check([violatingType]).ToList();

        Assert.Contains(violations, v => v.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void ItemCreationRule_DetectsViolation()
    {
        Assert.NotEmpty(ScannerArchitectureRules.ItemCreation(ViolationsNamespace).Check([typeof(CarrierCreatingClassifier)]));
    }

    [Theory]
    [InlineData(typeof(LockingEnricher), "Threading.Lock")]
    [InlineData(typeof(MonitorEnricher), "Threading.Monitor")]
    public void LockRule_DetectsViolation(Type violatingType, string expected)
    {
        var violations = ScannerArchitectureRules.Locks(ViolationsNamespace).Check([violatingType]).ToList();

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

        Assert.All(rules, rule => Assert.Empty(rule.Check([typeof(ReadOnlyResolver)])));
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
        var clean = new[] { typeof(ReadOnlyResolver) };

        var undetected = _violationTypes
            .Where(t => !t.IsNested && !clean.Contains(t))
            .Where(t => rules.All(r => !r.Check([t]).Any()))
            .Select(t => t.FullName)
            .ToList();

        Assert.Empty(undetected);
    }

    private static bool IsAnyWrite(MemberInfo target) => ScannerArchitectureRules.IsDatabaseAccess(target) || ScannerArchitectureRules.IsItemWrite(target);

    private static IEnumerable<string> GetUsers(ArchitectureRule rule)
        => _scannerTypes.Where(t => rule.Check([t]).Any()).Select(t => t.Name).Order(StringComparer.Ordinal);
}
