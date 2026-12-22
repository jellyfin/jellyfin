# Jellyfin.Scanner

The staged library scanner. It finds the media files of a library, works out what they are, gets their metadata, and stores the result.

- [How a scan works](#how-a-scan-works)
- [How items are recognised](#how-items-are-recognised)
- [Refreshing a single item](#refreshing-a-single-item)
- [Progress](#progress)
- [Settings](#settings)
- [Excluding files and folders](#excluding-files-and-folders)
- [Extending it from a plugin](#extending-it-from-a-plugin)
- [Deprecated and removed plugin interfaces](#deprecated-and-removed-plugin-interfaces)

## How a scan works

| Stage | What it does | Folder |
| --- | --- | --- |
| 1. File scan | Lists the files, leaves out the excluded ones, and compares the rest with what is stored | `FileScan` |
| 2. Identification | Decides what each file is, such as a movie, an episode or a subtitle | `Identification` |
| 2.5. Aggregation | Builds the items and the containers they belong to, such as series, seasons and albums | `Aggregation` |
| 3. Enrichment | Reads NFO files and media streams, and asks metadata and image providers | `Enrichment` |
| 4. Persistence | Plans all database changes of a part of the library and writes them in one go | `Persistence` |
| 5. Post-processing | Runs slow work such as trickplay images from a queue that survives a restart | `PostProcessing` |

At the end of a `Full` or `Incremental` scan, new genres, studios, and artists without a folder get their metadata and images. This has to wait until everything is stored, because the image of a genre is made from the images of its items.

A folder whose name contains `[boxset]`, or that holds a `collection.xml`, is a box set. If there is media in it, the box set contains that media. If not, it is a box set of its own, with the items that its `collection.xml` lists.

The other versions and additional parts of a video are items of their own, but they go through the stages together with it. Stage 3 probes each new or changed file among them, and Stage 4 gives them the metadata of the main video. If one cannot be read, it is stored without streams and tried again in the next scan.

`Orchestration` connects the stages. It also queues scan requests, so that each library is only scanned once at a time. `Identity` is not a stage: several of them use it to find out whether something is stored already.

A request has one of these modes:

| Mode | What is scanned |
| --- | --- |
| `Full` | Every file in the requested libraries, changed or not |
| `Incremental` | Only new, changed and removed files in the requested libraries |
| `Path` | Only the given paths |
| `MetadataOnly` | No files. The given items get their metadata again |
| `ImagesOnly` | No files. The given items get their images again |

## How items are recognised

A moved or renamed file keeps its item, and with it the ID, the watched state, and its place in playlists and collections. The scanner looks up what it finds by the path first. If nothing is stored there, it compares it with what is gone. These are compared, in this order:

| Order | The same | Recognises, for example |
| --- | --- | --- |
| 0 | Path | What is still in its place |
| 100 | File name and size | A file that is in another folder now |
| 200 | Provider IDs | Another file of the same movie, or a renamed series folder |
| 300 | Title, season and episode number, and size | An episode whose file name is spelled differently now |
| 400 | Modification date and size | A renamed file that also has another title |

- Only items of the same type can be the same. Extras also need to be of the same kind.
- A file is only compared with files that are found missing in the same scan of the same library. Each stored item is used once, and the first match in the table wins.
- A folder only takes over a stored item whose own folder is gone. A folder on a drive that is not connected is not gone. If both folders are there, they are two items. Two folders of the same series are one item if the library merges series automatically (`EnableAutomaticSeriesGrouping`).
- A season is found by its number within the series, and a series without a folder by its name. A container that nothing else identifies goes where its files went.
- Provider IDs that are about something else do not count, such as the album ID of a track. Neither does `0`.
- The provider ID of an episode only counts together with its season and episode number, because some metadata files give all episodes the ID of the series. An episode that gets another number and another file at the same time is therefore a new item.
- People, genres and studios are found by their name. The case does not matter by default, but accents do. For artists, accents and punctuation do not matter either.

### IDs

The ID of an item does not say what the item is, so the scanner does not work out an ID from a path to find an item. A new item gets an ID that is derived from its path. If an item that was moved away from there still has that ID, the new one gets a random ID.

The exceptions are the IDs that the rest of the server works out itself, from a path or a name. They have to stay as they are: those of additional parts of a video, of the folder of a library, and of people, genres, studios and artists without a folder.

### In the code

The rules are in one place. To compare something that was found with something that is stored, use these instead of comparing paths, names, dates or IDs yourself:

| To | Use |
| --- | --- |
| Find out whether items are the same | `IItemIdentityService` |
| Find out whether a file has changed, or a folder is gone | `IFileComparer` |
| Create an ID | `IItemIdGenerator` |
| Compare or sort paths, names and provider IDs | `IdentityKey` |

An architecture test fails if a stage creates an ID itself, or compares items with `BaseItem.Equals`, which only looks at the ID.

## Refreshing a single item

A refresh of something that is made from files goes through the scan queue: `MetadataOnly` for an item, with a `Path` scan before it for a folder, and a scan of the whole library for a library.

Some things are not made from files, so no scan finds them: user views, channels, Live TV, and the libraries themselves. `IItemRefresher` refreshes one such item right away, with the same enrichment and persistence stages. It also probes an item that is about to be played, because that cannot wait for a scan.

| To do this | Call |
| --- | --- |
| Scan libraries or paths | `ILibraryScanner.QueueScan` or `RunAsync` |
| Refresh an item some time soon | `IProviderManager.QueueRefresh` |
| Refresh an item, and everything in it, and wait for it | `IProviderManager.RefreshFullItem` |
| Refresh only this item, without waiting for a running scan | `IProviderManager.RefreshSingleItem` |

## Progress

| To get | Use |
| --- | --- |
| All running and queued scans, and the post-processing queue | `GET /Library/Refresh` |
| The scans that include an item | `GET /Items/{itemId}/Refresh` |
| What the scan of each library has done so far | `RefreshDetails` in `GET /Library/VirtualFolders`, and the `RefreshProgress` websocket message |
| The same on the server | `ILibraryScanner.GetScans`, `ProgressChanged` and `ScanCompleted` |

All of them need an administrator. A `POST` to one of the two `Refresh` addresses starts a refresh. It answers right away, before it is done.

- `State` is `Idle`, `Queued` or `Running`.
- Each scan has its mode, stage, percentage and start time. It also has the number of files found and identified, of items enriched and stored, and of post-processing jobs queued.
- The stages run at the same time for different items, so `Stage` is the furthest one that has started.
- An item is also `Running` while its whole library is scanned, even if nobody asked for a refresh of the item itself.
- Requests that overlap are merged. The result is shown as one scan.
- A finished scan is no longer listed.

## Settings

The settings are in `scanner.xml`, in the server's configuration folder. Create the file if it does not exist. Settings that are not in it keep their defaults. They can also be read and written through the API, at `/System/Configuration/scanner`. A `POST` replaces all of them, so send the complete object.

A value of zero or less means the default.

| Setting | Default | What it limits |
| --- | --- | --- |
| `FileScanMaxDegreeOfParallelism` | 1 | Folders of one library that are listed at once. Libraries are scanned one after another |
| `IdentificationMaxDegreeOfParallelism` | 0 (number of processors) | Files that are identified at once |
| `EnrichmentMaxDegreeOfParallelism` | 4 | Items that get metadata at once |
| `MetadataProviderLimits` | none | Requests to single online providers |
| `PersistenceMaxDegreeOfParallelism` | 1 | Nothing yet. There is always exactly one writer |
| `PostProcessingMaxDegreeOfParallelism` | 1 | Post-processing jobs of all types together |
| `PostProcessingJobLimits` | 1 for each type | Post-processing jobs of single types |

When to change them:

- **Several disks:** raise `FileScanMaxDegreeOfParallelism` if the folders of a library are on different disks. On a single hard disk, a higher value usually makes the scan slower.
- **A provider rejects requests:** add a limit for that provider rather than lowering `EnrichmentMaxDegreeOfParallelism`, which slows down everything else too.
- **Faster post-processing:** raise `PostProcessingMaxDegreeOfParallelism`. To run several jobs of the same type at once, raise the limit of that type as well.

```xml
<?xml version="1.0" encoding="utf-8"?>
<ScannerOptions>
  <MetadataProviderLimits>
    <MetadataProviderLimit>
      <ProviderName>TheMovieDb</ProviderName>
      <MaxDegreeOfParallelism>2</MaxDegreeOfParallelism>
      <MinimumIntervalMilliseconds>250</MinimumIntervalMilliseconds>
    </MetadataProviderLimit>
  </MetadataProviderLimits>
  <PostProcessingMaxDegreeOfParallelism>3</PostProcessingMaxDegreeOfParallelism>
  <PostProcessingJobLimits>
    <PostProcessingJobLimit>
      <JobType>Trickplay</JobType>
      <MaxDegreeOfParallelism>2</MaxDegreeOfParallelism>
    </PostProcessingJobLimit>
  </PostProcessingJobLimits>
</ScannerOptions>
```

In a provider limit, a `MaxDegreeOfParallelism` of zero means no limit. The job types are `ChapterImages`, `Trickplay`, `MediaSegments`, `Subtitles`, `Keyframes`, `Lyrics` and `AudioNormalization`.

One more setting matters during a scan. `KeepLibraryMonitorRunning` (default `true`) keeps watching for file changes while a scan runs. Set it to `false` if a network share cannot handle both at once.

## Excluding files and folders

A file or folder is left out as soon as one rule excludes it. Nothing inside an excluded folder is looked at.

### Built-in patterns

These always apply, whatever the case of the name:

| What | Names |
| --- | --- |
| Samples | `sample.*` and `*.sample.*` (extensions of up to five characters), and everything in a `sample` folder. The same for `minta` |
| Images of other tools | `small.jpg`, `albumart.jpg`, `thumbs.db` |
| Folders of other media software | `metadata`, `extrafanart`, `extrathumbs`, `.actors`, `.wd_tv`, `subs`, `ps3_update`, `ps3_vprm`, `TempRec`, `TempSBE` |
| Trickplay images | `*.trickplay` |
| NAS and system folders | `eaDir`, `@eaDir`, `#recycle`, `@Recycle`, `.@__thumb`, `$RECYCLE.BIN`, `System Volume Information`, `lost+found`, `.grab`, `.snapshot`, `.snapshots`, `.zfs` |
| Sync files | `*.bts`, `*.sync` |
| Hidden files and folders | Everything that starts with a dot |

The full list is in [BuiltInPatternIgnoreRule.cs](FileScan/Ignore/BuiltInPatternIgnoreRule.cs).

### `.ignore` files

Put a file named `.ignore` into a library folder to exclude things in that folder and below it.

- An **empty file** excludes the whole folder.
- Otherwise, each line is a pattern as in `.gitignore`. A line with an invalid pattern is skipped. If no valid line is left, the whole folder is excluded.
- Only the **closest** `.ignore` file applies, in the same folder or above it. Files further up are not added to it.
- Files above the library folder have no effect.
- Patterns are compared with the **full path**. A pattern that starts with `/` therefore starts at the root of the file system, not at the folder of the `.ignore` file.

Changes to the file apply from the next scan. The library monitor leaves out the same files and folders.

```gitignore
# Folders named "Unsorted"
Unsorted/
# All ISO images
*.iso
```

## Extending it from a plugin

Implement one of these interfaces from `MediaBrowser.Controller.Scanning` in a public class. The server finds it and creates one instance, with its dependencies injected.

There are two kinds. Some interfaces do a part of the work of a stage. The interceptors see what the stage has produced, and can change it before the next stage gets it.

| Stage | Do the work | See and change the result |
| --- | --- | --- |
| 1. File scan | `IFileScanProvider` finds files, `IScanIgnoreRule` excludes them | `IFileScanInterceptor`: each file, also unchanged ones |
| 2. Identification | `IFileClassificationProvider` decides what a file is | `IIdentificationInterceptor`: what each file was identified as |
| 2.5. Aggregation | `IContainerResolver` describes a container such as a series or an album | `IAggregationInterceptor`: each new or changed item and container, without metadata |
| 3. Enrichment | `IMetadataEnricher` gets the metadata of an item | `IEnrichmentInterceptor`: each item with its metadata, images and streams |
| 4. Persistence | `IScanAggregator` adds changes to a plan, or does something at the end of a scan | `IPersistenceInterceptor`: each plan before it is written, and what was written |
| 5. Post-processing | `IPostProcessingJobHandler` does slow work on single items after they are stored | `IPostProcessingInterceptor`: each job before and after it runs |

`IItemIdentityProvider` belongs to no single stage. It says what identifies an item. See [Recognising items](#recognising-items).

A plugin's `IContainerResolver`, `IMetadataEnricher` or `IPostProcessingJobHandler` replaces the built-in one for the same container, item or job. Use the interceptor to change only a part of the result.

About interceptors:

- They run in the order of `Order`, and each sees the changes of those before it.
- If one fails, the error is logged and the scan goes on without its change.
- The first two can return `null` to leave a file out of the scan. If the file is already in the library, its item stays as it is.
- `IEnrichmentInterceptor` has to set `MetadataChanged` or `ImagesChanged` after a change. Otherwise the item may not be stored.
- They are called for many items at once, so they must be thread safe, and the scan waits for them.

The scanner creates all of these, so a class that needs `ILibraryScanner` has to ask for `Lazy<ILibraryScanner>`.

To run something after a scan, implement `IScanAggregator.CompleteScanAsync`:

- It is called once everything is stored, in the order of `Order`. If one aggregator fails, the others still run.
- It can return a plan with changes to the library, or `null`.
- It can refresh single items with `IProviderManager.RefreshSingleItem`.
- It is also called after `Path` scans, which run whenever the library monitor finds a change. To leave those out, check `result.Request.Mode`.
- The next scan of the same library waits for it. Slow work on single items belongs in an `IPostProcessingJobHandler`.

`LibraryPosterAggregator` and `DatabaseStatisticsAggregator` in `Emby.Server.Implementations` are short examples.

Existing metadata, image and NFO providers keep working without changes.

### Recognising items

An `IItemIdentityProvider` adds a way to [recognise items](#how-items-are-recognised) that were moved or renamed. It returns keys for an item, and two items are the same if one of their keys is equal. This one uses the checksum that some file names contain, such as `Show - 01 [A1B2C3D4].mkv`:

```csharp
public sealed partial class ChecksumIdentityProvider : IItemIdentityProvider
{
    public string Name => "Checksum in the file name";

    // After the built-in providers.
    public int Order => 500;

    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item)
    {
        var match = ChecksumRegex().Match(Path.GetFileName(item.Path) ?? string.Empty);
        return match.Success ? [IdentityKey.Create("Checksum", match.Value.ToUpperInvariant())] : [];
    }

    [GeneratedRegex(@"\[[0-9A-Fa-f]{8}\]")]
    private static partial Regex ChecksumRegex();
}
```

- It adds to the built-in providers and does not replace them. `Order` decides which match wins. The built-in ones have 0 to 400.
- Return no keys if nothing is known about the item. Keys of different providers are never compared with each other, and the scanner checks the type of the items itself.
- `IdentityKey.Create` compares the values as they are, so remove what does not matter first, such as the case. `FromPath`, `FromName`, `FromProviderId` and `FromFile` do that already.
- For a file, everything in `ItemIdentity` can be known, including what the metadata providers found. A folder such as a series is looked up before that, and a stored one comes without its name and size. Its keys have to come from the path, the number, or the provider IDs in the folder name or NFO file.
- It is called for many items at once, so it must be thread safe. It must not use the database, and should not open files.
- If it fails, the error is logged and the scan goes on without its keys.

## Deprecated and removed plugin interfaces

This still works, but will be removed:

| Interface | Now | Use instead |
| --- | --- | --- |
| `IResolverIgnoreRule` | Applies to every scan | `IScanIgnoreRule` |

These are gone. A plugin that uses one of them has to be changed and built again. The ABI check of a pull request lists them as well:

| Removed | Use instead |
| --- | --- |
| `ILibraryPostScanTask` | `IScanAggregator.CompleteScanAsync` for a whole library, `IPostProcessingJobHandler` for single items |
| `IItemResolver`, `IMultiItemResolver`, `ItemResolver<T>`, `MultiItemResolverResult`, `ItemResolveArgs` | `IFileClassificationProvider`, and `IContainerResolver` for containers |
| `IMetadataService`, `MetadataService<TItem, TLookup>` | `IMetadataEnricher` |
| `IMetadataContainer`, `Series.RefreshAllMetadata`, `MusicAlbum.RefreshAllMetadata` | `IProviderManager.RefreshFullItem` |
| `ILibraryManager.ResolvePath`, `ResolvePaths`, `ResolveAlternateVersion`, `FindExtras` | `ILibraryManager.FindByPath` for stored items, `ILibraryScanner.QueueScan` with the mode `Path` for new ones |
| `ILibraryManager.IgnoreFile`, `ClearIgnoreRuleCache` | Nothing. Rules are read again for each scan |
| `ILibraryManager.NormalizeRootPathList` | Nothing. The scanner works out the folders of a library itself |
| `ILibraryManager.DeleteOrphanedCredits`, `IPeopleRepository.DeleteOrphanedCredits` | Nothing. A credit is deleted together with its last use |
| `BaseItem.RefreshMetadata` | `IProviderManager.RefreshSingleItem` |
| `BaseItem.ChangedExternally` | `IProviderManager.QueueRefresh`, which it called |
| `BaseItem.ReattachUserDataAsync` | `ILibraryManager.ReattachUserDataAsync` |
| `BaseItem.SupportsOwnedItems`, `SearchesContainingFolderForExtras`, `GetOwnedVersionIds`, `GetOwnerIdForExtra`, `RefreshedOwnedItems`, `RefreshMetadataForOwnedItem`, `RefreshMetadataForOwnedVideo` | Nothing. A scan stores extras and versions together with the item they belong to. An `IFileClassificationProvider` decides what is an extra |
| `Folder.ValidateChildren`, `ValidateChildrenInternal` | `ILibraryScanner.QueueScan` with the mode `Path` |
| `Folder.GetNonCachedChildren`, `SupportsShortcutChildren`, `RefreshLinkedChildren`, `BaseItem.GetFileSystemChildren` | `IFileScanProvider` to find files, `IContainerResolver` for the folders they are in |
| `Folder.ReleaseCachedChildren` | Nothing. A scan does not load the children of folders |
| `Folder.LimitedConcurrencyLibraryScheduler`, `ILimitedConcurrencyLibraryScheduler`, `LimitedConcurrencyLibraryScheduler` | The `MaxDegreeOfParallelism` [settings](#settings) of the stages |
| `FileData` | `IDirectoryService` |
| `LinkedChildComparer` | Nothing |

These are still there, but have other parameters:

| Member | Now |
| --- | --- |
| `ILibraryManager.ValidateTopLibraryFolders` | Without `removeRoot`. A library whose folder is gone is always removed |
| `ILibraryManager.AddParts`, `IProviderManager.AddParts` | Without resolvers, ignore rules, post-scan tasks and metadata services. Only the server calls them |

`ILibraryManager` and `IItemRepository` have new members, which a plugin class that implements one of them has to add.
