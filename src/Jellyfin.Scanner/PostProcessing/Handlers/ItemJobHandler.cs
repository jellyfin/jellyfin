using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.PostProcessing.Handlers;

/// <summary>
/// A handler for jobs that read the media file of an item.
/// </summary>
/// <typeparam name="TItem">The type of the items.</typeparam>
internal abstract class ItemJobHandler<TItem> : IPostProcessingJobHandler
    where TItem : BaseItem
{
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemJobHandler{TItem}"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    protected ItemJobHandler(ILibraryManager libraryManager, IFileSystem fileSystem)
    {
        LibraryManager = libraryManager;
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    public abstract string JobType { get; }

    /// <summary>
    /// Gets the library manager.
    /// </summary>
    protected ILibraryManager LibraryManager { get; }

    /// <inheritdoc />
    public async ValueTask<PostProcessingJobOutcome> HandleAsync(PostProcessingJob job, CancellationToken cancellationToken)
    {
        // A file that is not there may be back when the task of the job type runs the next time. Trying again soon does not help.
        if (LibraryManager.GetItemById(job.ItemId) is not TItem item || item.IsShortcut || !IsAvailable(item))
        {
            return PostProcessingJobOutcome.Skipped;
        }

        return await HandleAsync(item, LibraryManager.GetLibraryOptions(item), job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles a job for an item whose file exists.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="options">The options of the library the item is in.</param>
    /// <param name="job">The job.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome.</returns>
    protected abstract ValueTask<PostProcessingJobOutcome> HandleAsync(TItem item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether what an item is made from can be read.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns><c>true</c> if it can.</returns>
    protected bool IsAvailable(BaseItem item)
        => item.IsFileProtocol && (FileExists(item.Path) || _fileSystem.DirectoryExists(item.Path));

    /// <summary>
    /// Checks whether a file exists.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it exists.</returns>
    protected bool FileExists(string path) => _fileSystem.FileExists(path);
}
