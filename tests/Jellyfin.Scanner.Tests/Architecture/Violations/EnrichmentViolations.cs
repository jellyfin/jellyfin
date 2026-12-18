#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Enrichment;

/// <summary>
/// Violation: a Stage 3 type that saves the item it enriches, inside an async state machine.
/// </summary>
public sealed class ItemSavingEnricher
{
    public static async Task EnrichAsync(BaseItem item, CancellationToken cancellationToken)
    {
        item.Name = item.Name?.Trim();
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Violation: a Stage 3 type that queues a legacy refresh.
/// </summary>
public class QueueRefreshingEnricher
{
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;

    public QueueRefreshingEnricher(IProviderManager providerManager, IFileSystem fileSystem)
    {
        _providerManager = providerManager;
        _fileSystem = fileSystem;
    }

    public void Refresh(Guid id) => _providerManager.QueueRefresh(id, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Normal);
}

/// <summary>
/// Violation: a Stage 3 type that builds its own pipeline, inside a lambda.
/// </summary>
public sealed class ChannelEnricher
{
    public static Func<Channel<int>> GetFactory() => () => Channel.CreateBounded<int>(1);
}
