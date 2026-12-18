using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// The rules from the execution plan ("Rules for every card", 5 and 6), parameterised by root namespace so the
/// same rules can be run against deliberate violations in the test assembly.
/// </summary>
internal static class ScannerArchitectureRules
{
    /// <summary>
    /// Stages that must not touch the database (Stages 1 to 3, including 2.5).
    /// </summary>
    public static readonly IReadOnlyList<string> DatabaseFreeStages = ["FileScan", "Identification", "Aggregation", "Enrichment"];

    /// <summary>
    /// Stage components that must not decide on their own parallelism. The orchestrator and the post-processing
    /// queue worker are the only places allowed to fan out.
    /// </summary>
    public static readonly IReadOnlyList<string> SequentialStages = ["FileScan", "Identification", "Aggregation", "Enrichment", "Persistence", "PostProcessing.Handlers"];

    private static readonly HashSet<Type> _forbiddenDatabaseTypes =
    [
        typeof(IItemRepository),
        typeof(IPeopleRepository),
        typeof(IItemPersistenceService),
        typeof(IChapterRepository),
        typeof(IMediaStreamRepository),
        typeof(IMediaAttachmentRepository),
        typeof(IKeyframeRepository),
        typeof(IJellyfinDatabaseProvider),
        typeof(IDbContextFactory<>),
        typeof(DbSet<>)
    ];

    // ILibraryManager members that write to the database, including the "get" methods that create and save a
    // by-name item when it does not exist yet.
    private static readonly HashSet<string> _libraryManagerWriteMembers =
    [
        nameof(ILibraryManager.CreateItem),
        nameof(ILibraryManager.CreateItems),
        nameof(ILibraryManager.UpdateItemAsync),
        nameof(ILibraryManager.UpdateItemsAsync),
        nameof(ILibraryManager.DeleteItem),
        nameof(ILibraryManager.DeleteItemsUnsafeFast),
        nameof(ILibraryManager.UpdatePeople),
        nameof(ILibraryManager.UpdatePeopleAsync),
        nameof(ILibraryManager.UpsertLinkedChild),
        nameof(ILibraryManager.ReattachUserDataAsync),
        nameof(ILibraryManager.RerouteLinkedChildReferencesAsync),
        nameof(ILibraryManager.RunMetadataSavers),
        nameof(ILibraryManager.UpdateImagesAsync),
        nameof(ILibraryManager.ConvertImageToLocal),
        nameof(ILibraryManager.DeleteOrphanedCredits),
        nameof(ILibraryManager.AddVirtualFolder),
        nameof(ILibraryManager.RemoveVirtualFolder),
        nameof(ILibraryManager.AddMediaPath),
        nameof(ILibraryManager.UpdateMediaPath),
        nameof(ILibraryManager.RemoveMediaPath),
        nameof(ILibraryManager.ValidateMediaLibrary),
        nameof(ILibraryManager.ValidateTopLibraryFolders),
        nameof(ILibraryManager.QueueLibraryScan),
        nameof(ILibraryManager.GetOrCreatePerson),
        nameof(ILibraryManager.GetArtist),
        nameof(ILibraryManager.GetStudio),
        nameof(ILibraryManager.GetGenre),
        nameof(ILibraryManager.GetMusicGenre),
        nameof(ILibraryManager.GetYear)
    ];

    // BaseItem members that persist the item (directly or through a metadata refresh).
    private static readonly HashSet<string> _baseItemWriteMembers =
    [
        nameof(BaseItem.UpdateToRepositoryAsync),
        nameof(BaseItem.RefreshMetadata),
        nameof(Folder.ValidateChildren)
    ];

    // IProviderManager members that refresh and save items.
    private static readonly HashSet<string> _providerManagerWriteMembers =
    [
        nameof(IProviderManager.RefreshSingleItem),
        nameof(IProviderManager.RefreshFullItem),
        nameof(IProviderManager.QueueRefresh),
        nameof(IProviderManager.SaveMetadataAsync)
    ];

    private static readonly HashSet<string> _taskFanOutMembers =
    [
        nameof(Task.WhenAll),
        nameof(Task.WhenEach),
        nameof(Task.Run)
    ];

    /// <summary>
    /// Creates the rules for a root namespace.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rules.</returns>
    public static IReadOnlyList<ArchitectureRule> Create(string rootNamespace) =>
    [
        new ArchitectureRule(
            "Stages 1-3 never touch the database",
            DatabaseFreeStages.Select(s => rootNamespace + "." + s).ToList(),
            IsDatabaseAccess),
        new ArchitectureRule(
            "Stages never decide on their own parallelism",
            SequentialStages.Select(s => rootNamespace + "." + s).ToList(),
            IsOwnParallelism)
    ];

    /// <summary>
    /// Checks whether a referenced type or member reads or writes the database directly, or writes through a manager.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if the reference is forbidden for Stages 1 to 3.</returns>
    public static bool IsDatabaseAccess(MemberInfo target)
    {
        if (target is Type type)
        {
            return _forbiddenDatabaseTypes.Contains(type)
                || (type.IsGenericType && _forbiddenDatabaseTypes.Contains(type.GetGenericTypeDefinition()))
                || typeof(DbContext).IsAssignableFrom(type);
        }

        if (target is not MethodBase method || method.DeclaringType is not { } declaringType)
        {
            return false;
        }

        return (typeof(ILibraryManager).IsAssignableFrom(declaringType) && _libraryManagerWriteMembers.Contains(method.Name))
            || (typeof(BaseItem).IsAssignableFrom(declaringType) && _baseItemWriteMembers.Contains(method.Name))
            || (typeof(IProviderManager).IsAssignableFrom(declaringType) && _providerManagerWriteMembers.Contains(method.Name));
    }

    /// <summary>
    /// Checks whether a referenced type or member starts parallel work.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if the reference is forbidden for stage components.</returns>
    public static bool IsOwnParallelism(MemberInfo target)
    {
        if (target is Type type)
        {
            return type == typeof(Parallel)
                || type == typeof(ParallelEnumerable)
                || type == typeof(Thread)
                || string.Equals(type.Namespace, "System.Threading.Channels", StringComparison.Ordinal);
        }

        if (target is not MethodBase method || method.DeclaringType is not { } declaringType)
        {
            return false;
        }

        return (declaringType == typeof(Task) && _taskFanOutMembers.Contains(method.Name))
            || (declaringType == typeof(TaskFactory) || (declaringType.IsGenericType && declaringType.GetGenericTypeDefinition() == typeof(TaskFactory<>)))
            || (declaringType == typeof(ThreadPool) && method.Name.Contains("QueueUserWorkItem", StringComparison.Ordinal));
    }
}
