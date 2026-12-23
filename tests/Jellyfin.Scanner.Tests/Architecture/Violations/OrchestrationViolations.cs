#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Orchestration;

/// <summary>
/// Violation: the orchestration saves the watched state.
/// </summary>
public static class UserDataSavingPipeline
{
    public static void Run(IUserDataManager userData, User user, BaseItem item)
        => userData.SaveUserData(user, item, new UserItemData { Key = string.Empty }, UserDataSaveReason.Import, CancellationToken.None);
}

/// <summary>
/// Violation: the orchestration saves an item.
/// </summary>
public static class ItemUpdatingPipeline
{
    public static Task RunAsync(ILibraryManager libraryManager, BaseItem item)
        => libraryManager.UpdateItemAsync(item, item, ItemUpdateType.MetadataEdit, CancellationToken.None);
}

/// <summary>
/// Violation: an orchestration type that asks an online provider.
/// </summary>
public static class OnlinePipeline
{
    public static Task<MetadataResult<Movie>> AskAsync(IRemoteMetadataProvider<Movie, MovieInfo> provider, MovieInfo info) => provider.GetMetadata(info, CancellationToken.None);
}

/// <summary>
/// Violation: the orchestration tells from the extension what a file is.
/// </summary>
public static class ExtensionCheckingPipeline
{
    public static bool IsImage(string path) => Path.GetExtension(path) is ".iso";
}
