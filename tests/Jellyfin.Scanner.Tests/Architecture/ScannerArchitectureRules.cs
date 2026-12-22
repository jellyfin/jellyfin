using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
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
    public static readonly IReadOnlyList<string> DatabaseFreeStages = ["FileScan", "Identification", "Identity", "Aggregation", "Enrichment"];

    /// <summary>
    /// Stage components that must not decide on their own parallelism. The orchestrator and the post-processing
    /// queue worker are the only places allowed to fan out.
    /// </summary>
    public static readonly IReadOnlyList<string> SequentialStages = ["FileScan", "Identification", "Identity", "Aggregation", "Enrichment", "Persistence", "PostProcessing.Handlers"];

    /// <summary>
    /// Everything that works with items before they are stored. Only the <c>Identity</c> namespace creates IDs and tells which items
    /// are the same.
    /// </summary>
    public static readonly IReadOnlyList<string> IdentityUsers = ["FileScan", "Identification", "Aggregation", "Enrichment", "Persistence", "Orchestration"];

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

    // BaseItem members that persist the item.
    private static readonly HashSet<string> _baseItemWriteMembers =
    [
        nameof(BaseItem.UpdateToRepositoryAsync)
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

    // ILibraryManager members that work out an ID from a path or a name.
    private static readonly HashSet<string> _libraryManagerIdMembers =
    [
        nameof(ILibraryManager.GetNewItemId),
        nameof(ILibraryManager.GetPersonId),
        nameof(ILibraryManager.GetArtistId),
        nameof(ILibraryManager.GetStudioId),
        nameof(ILibraryManager.GetGenreId),
        nameof(ILibraryManager.GetMusicGenreId)
    ];

    // Services that save items on their own.
    private static readonly HashSet<Type> _itemWritingTypes =
    [
        typeof(IItemPersistenceService),
        typeof(ICollectionManager),
        typeof(IPlaylistManager)
    ];

    private static readonly HashSet<string> _itemRepositoryWriteMembers =
    [
        nameof(IItemRepository.ApplyPersistencePlanAsync),
        nameof(IItemRepository.UpdateDateLastSavedAsync)
    ];

    // LINQ methods that compare the elements themselves.
    private static readonly HashSet<string> _elementComparingMembers =
    [
        nameof(Enumerable.Contains),
        nameof(Enumerable.Distinct),
        nameof(Enumerable.Except),
        nameof(Enumerable.Intersect),
        nameof(Enumerable.SequenceEqual),
        nameof(Enumerable.ToHashSet),
        nameof(Enumerable.Union)
    ];

    // LINQ methods that compare a key, which is their second type argument.
    private static readonly HashSet<string> _keyComparingMembers =
    [
        nameof(Enumerable.DistinctBy),
        nameof(Enumerable.ExceptBy),
        nameof(Enumerable.GroupBy),
        nameof(Enumerable.IntersectBy),
        nameof(Enumerable.ToDictionary),
        nameof(Enumerable.ToLookup),
        nameof(Enumerable.UnionBy)
    ];

    private static readonly HashSet<string> _listComparingMembers =
    [
        nameof(List<BaseItem>.Contains),
        nameof(List<BaseItem>.IndexOf),
        nameof(List<BaseItem>.Remove)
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
            IsOwnParallelism),
        new ArchitectureRule(
            "Only the ID generator creates IDs",
            IdentityUsers.Select(s => rootNamespace + "." + s).ToList(),
            IsIdCreation),
        new ArchitectureRule(
            "Equal items only have the same ID, so the identity service has to tell whether they are the same",
            IdentityUsers.Append("Identity").Select(s => rootNamespace + "." + s).ToList(),
            IsItemEquality)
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

        return IsWriteThroughManager(method, declaringType);
    }

    /// <summary>
    /// Checks whether a referenced type or member saves or deletes items, which only the executor of Stage 4 should do.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemWrite(MemberInfo target)
        => target is Type type
            ? _itemWritingTypes.Contains(type)
            : target is MethodBase { DeclaringType: { } declaringType } method
                && ((typeof(IItemRepository).IsAssignableFrom(declaringType) && _itemRepositoryWriteMembers.Contains(method.Name)) || IsWriteThroughManager(method, declaringType));

    /// <summary>
    /// Checks whether a referenced member tells the kind of a file from its extension.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if only Stages 1 and 2 may use it for the files that a scan finds.</returns>
    public static bool IsExtensionCheck(MemberInfo target)
        => target is MethodBase { Name: nameof(Path.GetExtension) or nameof(Path.HasExtension) } method && method.DeclaringType == typeof(Path);

    /// <summary>
    /// Checks whether a referenced member creates a plan or something in it, or belongs to the planner.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if only Stage 4 may use it.</returns>
    public static bool IsPlanning(MemberInfo target)
        => target is ConstructorInfo { DeclaringType: { } created }
            ? created == typeof(PersistencePlan) || created == typeof(PersistenceOperation) || created == typeof(PersistenceInput) || created == typeof(PlanState)
            : target is Type type && (type == typeof(VersionPlanner) || type == typeof(MoveMatcher) || type == typeof(IPersistencePlanner));

    /// <summary>
    /// Checks whether a referenced member tells the type of a library.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsLibraryType(MemberInfo target) => target is MethodInfo { ReturnType: { } type } && type == typeof(CollectionType?);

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

    /// <summary>
    /// Checks whether a referenced member creates the ID of an item.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if only the ID generator may use it.</returns>
    public static bool IsIdCreation(MemberInfo target)
        => target is MethodBase { DeclaringType: { } declaringType } method
            && ((typeof(ILibraryManager).IsAssignableFrom(declaringType) && _libraryManagerIdMembers.Contains(method.Name))
                || (declaringType == typeof(Guid) && method.Name is nameof(Guid.NewGuid) or nameof(Guid.CreateVersion7))
                || string.Equals(method.Name, nameof(BaseExtensions.GetMD5), StringComparison.Ordinal));

    /// <summary>
    /// Checks whether a referenced type or member compares items with <see cref="BaseItem.Equals(BaseItem)"/>, which only looks at
    /// the ID.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemEquality(MemberInfo target)
    {
        if (target is not MethodBase { DeclaringType: { } declaringType } method)
        {
            return false;
        }

        // A dictionary or a set of items. Not EqualityComparer<T>, which is in the generated code of every record that has an item.
        if (declaringType.IsGenericType && IsItem(declaringType.GetGenericArguments()[0]))
        {
            var definition = declaringType.GetGenericTypeDefinition();
            return definition == typeof(HashSet<>)
                || definition == typeof(Dictionary<,>)
                || definition == typeof(ConcurrentDictionary<,>)
                || (definition.IsAssignableTo(typeof(IEnumerable)) && _listComparingMembers.Contains(method.Name));
        }

        if (declaringType == typeof(Enumerable) && method.IsGenericMethod)
        {
            var arguments = method.GetGenericArguments();
            return (_elementComparingMembers.Contains(method.Name) && IsItem(arguments[0]))
                || (_keyComparingMembers.Contains(method.Name) && IsItem(arguments[1]));
        }

        return IsItem(declaringType) && string.Equals(method.Name, nameof(BaseItem.Equals), StringComparison.Ordinal);

        static bool IsItem(Type type) => type.IsAssignableTo(typeof(BaseItem));
    }

    private static bool IsWriteThroughManager(MethodBase method, Type declaringType)
        => (typeof(ILibraryManager).IsAssignableFrom(declaringType) && _libraryManagerWriteMembers.Contains(method.Name))
            || (typeof(BaseItem).IsAssignableFrom(declaringType) && _baseItemWriteMembers.Contains(method.Name))
            || (typeof(IProviderManager).IsAssignableFrom(declaringType) && _providerManagerWriteMembers.Contains(method.Name));
}
