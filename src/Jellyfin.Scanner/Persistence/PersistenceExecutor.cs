using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Persistence.Deletion;
using Jellyfin.Scanner.Persistence.Events;
using Jellyfin.Scanner.Persistence.Savers;
using Jellyfin.Scanner.Persistence.UserData;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Stage 4: writes plans and does what follows from them.
/// </summary>
internal sealed class PersistenceExecutor : IPersistenceExecutor
{
    private readonly IItemRepository _itemRepository;
    private readonly IExternalDataManager _externalDataManager;
    private readonly UserDataKeyReader _userDataKeys;
    private readonly LibraryEventPublisher _events;
    private readonly ItemFileCleaner _files;
    private readonly VersionImages _images;
    private readonly MetadataSaveQueue _savers;
    private readonly ILogger<PersistenceExecutor> _logger;
    private readonly IPostProcessingQueue? _postProcessing;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersistenceExecutor"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="externalDataManager">Deletes data that was extracted from media files.</param>
    /// <param name="userDataKeys">Reads the keys of user data.</param>
    /// <param name="events">Raises the events.</param>
    /// <param name="files">Deletes the files of deleted items.</param>
    /// <param name="images">Copies the images of versions.</param>
    /// <param name="savers">Writes metadata files.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="postProcessing">The queue of Stage 5, if there is one.</param>
    public PersistenceExecutor(
        IItemRepository itemRepository,
        IExternalDataManager externalDataManager,
        UserDataKeyReader userDataKeys,
        LibraryEventPublisher events,
        ItemFileCleaner files,
        VersionImages images,
        MetadataSaveQueue savers,
        ILogger<PersistenceExecutor> logger,
        IPostProcessingQueue? postProcessing = null)
    {
        _itemRepository = itemRepository;
        _externalDataManager = externalDataManager;
        _userDataKeys = userDataKeys;
        _events = events;
        _files = files;
        _images = images;
        _savers = savers;
        _logger = logger;
        _postProcessing = postProcessing;
    }

    /// <inheritdoc />
    public async ValueTask<PersistenceResult> ExecuteAsync(PersistencePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.IsEmpty && plan.CheckedItems.Count + plan.OutdatedItems.Count == 0)
        {
            return new PersistenceResult { Plan = plan, Committed = true };
        }

        IReadOnlyList<Guid> reroutedIds;
        try
        {
            // Before the plan, which writes the new chapters.
            foreach (var operation in plan.Operations.Where(o => o is { Kind: not (PersistenceOperationKind.Insert or PersistenceOperationKind.Delete), Source.WasFileModified: true }))
            {
                await _externalDataManager.DeleteExternalItemDataAsync(operation.Item!, cancellationToken).ConfigureAwait(false);
            }

            _images.Copy(plan);
            plan = _userDataKeys.AddKeys(plan);
            reroutedIds = await _itemRepository.ApplyPersistencePlanAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _userDataKeys.Revert(plan);
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            _logger.LogError(ex, "Nothing was saved for {Container} in library {LibraryId}", plan.SubtreeRoot, plan.LibraryId);
            return new PersistenceResult { Plan = plan, Error = ex };
        }

        // It is committed now. What is left must not be skipped because the scan is cancelled.
        _files.Delete(plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Delete).Select(o => o.Item!));
        _events.Publish(plan, reroutedIds);
        _savers.Enqueue(plan);
        var queuedJobs = 0;
        if (_postProcessing is not null && plan.FollowUpJobs.Count > 0)
        {
            try
            {
                queuedJobs = await _postProcessing.EnqueueAsync(plan.FollowUpJobs, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The items are saved. The scheduled tasks find out later what is missing.
                _logger.LogError(ex, "The follow-up work for {Container} in library {LibraryId} was not queued", plan.SubtreeRoot, plan.LibraryId);
            }
        }

        return new PersistenceResult
        {
            Plan = plan,
            Committed = true,
            QueuedJobs = queuedJobs,
            Inserted = GetIds(plan, PersistenceOperationKind.Insert),
            Updated = GetIds(plan, PersistenceOperationKind.Update),
            Moved = GetIds(plan, PersistenceOperationKind.Move),
            Deleted = GetIds(plan, PersistenceOperationKind.Delete)
        };
    }

    private static List<Guid> GetIds(PersistencePlan plan, PersistenceOperationKind kind)
        => plan.Operations.Where(o => o.Kind == kind).Select(o => o.ItemId).ToList();
}
