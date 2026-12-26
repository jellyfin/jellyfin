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
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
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
internal static partial class ScannerArchitectureRules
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

    /// <summary>
    /// The first two stages. They work with files, and Stage 2.5 makes items of them.
    /// </summary>
    public static readonly IReadOnlyList<string> ItemFreeStages = ["FileScan", "Identification"];

    /// <summary>
    /// Everything that gets the result of Stage 2.
    /// </summary>
    public static readonly IReadOnlyList<string> IdentificationUsers = ["Aggregation", "Enrichment", "Persistence", "PostProcessing", "Orchestration"];

    /// <summary>
    /// The folders of the scanner in the order in which they build on each other. None of them may use a later one.
    /// </summary>
    public static readonly IReadOnlyList<string> FolderOrder =
    [
        "Configuration",
        "Interception",
        "Threading",
        "Identity",
        "FileScan",
        "Identification",
        "Aggregation",
        "Enrichment",
        "Persistence",
        "PostProcessing",
        "Orchestration"
    ];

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
        nameof(ILibraryManager.GetYear),
        nameof(ILibraryManager.GetNamedView),
        nameof(ILibraryManager.GetShadowView)
    ];

    // Members of items that write to the database. A test makes sure that none is missing.
    private static readonly HashSet<string> _baseItemWriteMembers =
    [
        nameof(BaseItem.UpdateToRepositoryAsync),
        nameof(BaseItem.DeleteImageAsync),
        nameof(BaseItem.SwapImagesAsync),
        nameof(BaseItem.MarkPlayed),
        nameof(BaseItem.MarkUnplayed),
        nameof(Video.PropagatePlayedState),
        nameof(Folder.AddChild),
        nameof(MusicAlbum.GetMusicArtist),
        "get_" + nameof(MusicAlbum.MusicArtist)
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
        nameof(Task.WhenAny),
        nameof(Task.WhenEach),
        nameof(Task.WaitAll),
        nameof(Task.WaitAny),
        nameof(Task.Run),
        nameof(Task.Start)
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

    // Services that save items on their own, and direct access to the tables.
    private static readonly HashSet<Type> _itemWritingTypes =
    [
        typeof(IItemPersistenceService),
        typeof(ICollectionManager),
        typeof(IPlaylistManager),
        typeof(IDbContextFactory<>)
    ];

    // Everything else in a repository counts as a write, so that a new member cannot be forgotten here.
    private static readonly string[] _repositoryReadPrefixes = ["Get", "get_", "Find", "Retrieve", "ItemExists"];

    // Members of other services that write to the database.
    private static readonly Dictionary<Type, HashSet<string>> _serviceWriteMembers = new()
    {
        [typeof(IChapterManager)] = [nameof(IChapterManager.SaveChapters), nameof(IChapterManager.DeleteChapterDataAsync)],
        [typeof(IExternalDataManager)] = [nameof(IExternalDataManager.DeleteExternalItemDataAsync)],
        [typeof(IUserDataManager)] = [nameof(IUserDataManager.SaveUserData), nameof(IUserDataManager.ResetPlaybackStreamSelections)]
    };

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
    /// Creates all rules for a root namespace.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rules.</returns>
    public static IReadOnlyList<ArchitectureRule> Create(string rootNamespace) =>
    [
        Database(rootNamespace),
        Parallelism(rootNamespace),
        Ids(rootNamespace),
        ItemEquality(rootNamespace),
        ItemCreation(rootNamespace),
        MediaTypes(rootNamespace),
        FileIdentification(rootNamespace),
        IdentificationHelpers(rootNamespace),
        Planning(rootNamespace),
        ItemWrites(rootNamespace),
        Locks(rootNamespace),
        ItemCache(rootNamespace),
        ItemSharing(rootNamespace),
        .. Services(rootNamespace),
        .. CreateFolderOrder(rootNamespace)
    ];

    /// <summary>
    /// Creates the rule that keeps Stages 1 to 3 from using the database.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule Database(string rootNamespace)
        => new("Stages 1-3 never touch the database", GetNamespaces(rootNamespace, DatabaseFreeStages), IsDatabaseAccess);

    /// <summary>
    /// Creates the rule that leaves parallel work to the orchestration.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule Parallelism(string rootNamespace)
        => new("Stages never decide on their own parallelism", GetNamespaces(rootNamespace, SequentialStages), IsOwnParallelism);

    /// <summary>
    /// Creates the rule that leaves IDs to the ID generator.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule Ids(string rootNamespace)
        => new("Only the ID generator creates IDs", GetNamespaces(rootNamespace, IdentityUsers), IsIdCreation);

    /// <summary>
    /// Creates the rule that leaves it to the identity service to tell which items are the same.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule ItemEquality(string rootNamespace)
        => new("Equal items only have the same ID, so the identity service has to tell whether they are the same", GetNamespaces(rootNamespace, IdentityUsers.Append("Identity")), IsItemEquality);

    /// <summary>
    /// Creates the rule that leaves the creation of items to Stage 2.5.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule ItemCreation(string rootNamespace)
        => new("Stages 1 and 2 do not create items", GetNamespaces(rootNamespace, ItemFreeStages), IsItemCreation);

    /// <summary>
    /// Creates the rule that keeps Stage 1 from knowing what kind of media a file is.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule MediaTypes(string rootNamespace)
        => new("Stage 1 does not know the kind of media", GetNamespaces(rootNamespace, ["FileScan"]), IsMediaType);

    /// <summary>
    /// Creates the rule that leaves it to Stage 2 to tell what a file is.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule FileIdentification(string rootNamespace)
        => new("Only Stage 2 tells from the name what a file is", GetNamespaces(rootNamespace, IdentificationUsers), IsFileIdentification);

    /// <summary>
    /// Creates the rule that keeps Stages 3 to 5 from doing the work of Stage 2 with its own classes. They get its result.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule IdentificationHelpers(string rootNamespace)
    {
        var identification = new ArchitectureRule(string.Empty, [rootNamespace + ".Identification"], _ => false);
        return new(
            "Stages 3 to 5 take over what Stage 2 found out",
            GetNamespaces(rootNamespace, ["Enrichment", "Persistence", "PostProcessing"]),
            target => (target as Type ?? target.DeclaringType) is { } type && identification.AppliesTo(type));
    }

    /// <summary>
    /// Creates the rule that leaves planning to Stage 4.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule Planning(string rootNamespace)
        => new("Only Stage 4 makes plans", GetNamespaces(rootNamespace, ["Orchestration"]), IsPlanning);

    /// <summary>
    /// Creates the rule that leaves writing to the executor.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule ItemWrites(string rootNamespace)
        => new("Only the executor writes items", [rootNamespace], IsItemWrite);

    /// <summary>
    /// Creates the rule that forbids plain locks.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule Locks(string rootNamespace)
        => new("Nothing uses plain locks", [rootNamespace], IsLock);

    /// <summary>
    /// Creates the rule that keeps items out of the cache of the server until they are saved.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule ItemCache(string rootNamespace)
        => new("Only saved items get into the cache that the whole server uses", [rootNamespace], IsItemPublishing);

    /// <summary>
    /// Creates the rule that limits who can let others find items that are not saved.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>The rule.</returns>
    public static ArchitectureRule ItemSharing(string rootNamespace)
        => new("Unsaved items are only shared for lookups by ID", [rootNamespace], IsItemSharing);

    /// <summary>
    /// Creates the rules that keep every folder from using a later one.
    /// </summary>
    /// <param name="rootNamespace">The root namespace, for example <c>Jellyfin.Scanner</c>.</param>
    /// <returns>A rule for every folder but the last.</returns>
    public static IReadOnlyList<ArchitectureRule> CreateFolderOrder(string rootNamespace)
        => FolderOrder.SkipLast(1).Select((folder, i) =>
        {
            var later = new ArchitectureRule(string.Empty, FolderOrder.Skip(i + 1).Select(f => rootNamespace + "." + f).ToList(), _ => false);
            return new ArchitectureRule(
                folder + " does not use what comes after it",
                [rootNamespace + "." + folder],
                target => (target as Type ?? target.DeclaringType) is { } type && later.AppliesTo(type));
        }).ToList();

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
    /// Checks whether a referenced type or member saves or deletes items or what belongs to them, which only the executor of Stage 4
    /// should do.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemWrite(MemberInfo target)
        => target is Type type
            ? _itemWritingTypes.Contains(type.IsGenericType ? type.GetGenericTypeDefinition() : type) || typeof(DbContext).IsAssignableFrom(type)
            : target is MethodBase { DeclaringType: { } declaringType } method
                && ((IsRepository(declaringType) && !_repositoryReadPrefixes.Any(p => method.Name.StartsWith(p, StringComparison.Ordinal)))
                    || (_serviceWriteMembers.TryGetValue(declaringType, out var members) && members.Contains(method.Name))
                    || IsWriteThroughManager(method, declaringType));

    /// <summary>
    /// Checks whether a referenced type or member tells from the name of a file what it is.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if only Stage 2 may use it for the files that a scan finds.</returns>
    public static bool IsFileIdentification(MemberInfo target)
        => (target as Type ?? target.DeclaringType)?.Namespace?.StartsWith("Emby.Naming", StringComparison.Ordinal) == true
            || (target is MethodBase { Name: nameof(Path.GetExtension) or nameof(Path.HasExtension) } method && method.DeclaringType == typeof(Path));

    /// <summary>
    /// Checks whether a referenced member creates an item.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemCreation(MemberInfo target) => target is ConstructorInfo { DeclaringType: { } type } && type.IsAssignableTo(typeof(BaseItem));

    /// <summary>
    /// Checks whether a referenced type or member is a plain lock.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsLock(MemberInfo target) => (target as Type ?? target.DeclaringType) is { } type && (type == typeof(Lock) || type == typeof(Monitor));

    /// <summary>
    /// Checks whether a referenced member puts an item in the cache of the library manager.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemPublishing(MemberInfo target) => target is MethodBase { Name: nameof(ILibraryManager.RegisterItem) } method && method.DeclaringType == typeof(ILibraryManager);

    /// <summary>
    /// Checks whether a referenced member lets others find items that are not saved.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsItemSharing(MemberInfo target) => target is MethodBase { Name: nameof(FileScanScope.Connect) } method && method.DeclaringType == typeof(FileScanScope);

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
    /// Checks whether a referenced type or member tells the kind of media: the type of a library, a file or a stored item.
    /// </summary>
    /// <param name="target">The referenced type or member.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool IsMediaType(MemberInfo target)
        => target is Type type
            ? type == typeof(MediaKind) || type == typeof(BaseItemKind) || type == typeof(KnownItem)
            : target is MethodInfo { ReturnType: { } result } && result == typeof(CollectionType?);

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
            || IsTaskCollection(method, declaringType)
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

    private static IReadOnlyList<string> GetNamespaces(string rootNamespace, IEnumerable<string> folders) => folders.Select(f => rootNamespace + "." + f).ToList();

    private static bool IsRepository(Type type) => type.IsInterface && type.Namespace == typeof(IItemRepository).Namespace;

    // Tasks in a list have been started together. Dictionaries of tasks are fine, they are there to do the same work only once.
    private static bool IsTaskCollection(MethodBase method, Type declaringType)
    {
        if (declaringType == typeof(Enumerable))
        {
            return method.IsGenericMethod && method.GetGenericArguments().Any(IsTask);
        }

        return declaringType.IsGenericType
            && declaringType.IsAssignableTo(typeof(IEnumerable))
            && declaringType.GetGenericArguments() is [var element]
            && IsTask(element);

        static bool IsTask(Type type)
            => type.IsAssignableTo(typeof(Task)) || type == typeof(ValueTask) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>));
    }

    private static bool IsWriteThroughManager(MethodBase method, Type declaringType)
        => (typeof(ILibraryManager).IsAssignableFrom(declaringType) && _libraryManagerWriteMembers.Contains(method.Name))
            || (typeof(BaseItem).IsAssignableFrom(declaringType) && _baseItemWriteMembers.Contains(method.Name))
            || (typeof(IProviderManager).IsAssignableFrom(declaringType) && _providerManagerWriteMembers.Contains(method.Name));
}
