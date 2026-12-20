using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Stands in for the NFO readers, which open files themselves: returns the metadata the fixture defines for a path.
/// </summary>
/// <typeparam name="TItem">The item type.</typeparam>
/// <param name="library">The scanned library.</param>
internal sealed class InMemoryMetadataProvider<TItem>(FixtureLibrary library) : ILocalMetadataProvider<TItem>, IHasItemChangeMonitor
    where TItem : BaseItem, new()
{
    public string Name => "In-memory";

    public bool HasChanged(BaseItem item, IDirectoryService directoryService)
    {
        // The same rule as for the real files: they count if they are newer than what is stored.
        var folder = item.IsFolder ? item.Path : Path.GetDirectoryName(item.Path);
        return !string.IsNullOrEmpty(folder)
            && directoryService.GetFiles(folder).Any(f => (f.Extension == ".nfo" || f.Name == "collection.xml")
                && (item.IsFolder || Path.GetFileNameWithoutExtension(f.FullName) == item.FileNameWithoutExtension)
                && f.LastWriteTimeUtc > item.DateLastSaved);
    }

    public Task<MetadataResult<TItem>> GetMetadata(ItemInfo info, IDirectoryService directoryService, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<TItem>();
        if (library.FindMetadata(info.Path) is { } apply)
        {
            result.Item = new TItem();
            result.HasMetadata = true;
            apply(result.Item);
            if (library.People.TryGetValue(Path.GetRelativePath(library.RootPath, info.Path).Replace('\\', '/'), out var people))
            {
                result.People = [.. people];
            }
        }

        return Task.FromResult(result);
    }
}
