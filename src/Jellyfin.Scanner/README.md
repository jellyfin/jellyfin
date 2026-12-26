# Jellyfin.Scanner

The staged library scanner. It finds the media files of a library, works out what they are, gets their metadata, and stores the result.

- [How a scan works](#how-a-scan-works)
- [How items are recognised](#how-items-are-recognised)
- [Refreshing a single item](#refreshing-a-single-item)
- [Progress](#progress)
- [Settings](#settings)
- [When post-processing runs](#when-post-processing-runs)
- [Excluding files and folders](#excluding-files-and-folders)
- [Rules for the code](#rules-for-the-code)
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

`Orchestration` connects the stages, decides how much runs at once, and queues scan requests. Each library is only scanned once at a time, but different libraries can be scanned at the same time. A [refresh of items that are stored already](#refreshing-a-single-item) can run next to a scan. `Identity` is not a stage: several of them use it to find out whether something is stored already.

Stages 1 to 2.5 go through a whole library first, because what a file is can depend on the files around it. Then the library is divided into transactions. A series or an artist is never split, and small parts share a transaction. While one is written, Stage 3 already works on the next ones. If a transaction fails, its parts are stored one by one, so that one broken item does not keep the others out.

Two things can happen while a scan works on an item:

- **Somebody else saves it**, for example in the metadata editor. Stage 4 then keeps their version, and the item goes through Stage 3 again with it. After three more attempts, the scan leaves the item as it is and logs a warning.
- **A provider fails or takes too long.** This only leaves out what that provider would have found. The next scan asks it again.

Some things have to wait until everything else is stored. They come at the end of a scan, in this order:

1. Playlists and box sets in a library folder are read, because their files can name anything in any library.
2. Genres, studios, people and artists that nothing uses any more are deleted, and automatic collections are updated.
3. New genres, studios, and artists without a folder get their metadata and images. The image of a genre is made from the images of its items. This only happens in `ScanAll` and `ScanChanged` scans that may ask online providers.

An album is refreshed as a whole when one of its songs is new or changed, because its runtime, artists and genres come from the songs. A deleted song only counts the next time.

### Versions and parts of a video

The other versions and additional parts of a video are items of their own, but they go through the stages together with it. Stage 2 tells what kind of file each one is, such as an ISO image or a 3D video. Stage 3 probes each new or changed file among them, and Stage 4 gives them the metadata of the main video. If one cannot be read, it is stored without streams and tried again in the next scan.

If the main version is deleted, one of the others takes its place. It gets the watched state of the deleted one and its entries in playlists and collections. If the main version is moved away instead, it keeps those, and one of the others becomes the main version of the rest. Each version has its own copy of the images that the server has downloaded, so it never loses them with another one.

### What a folder stands for

| Folder | What it is |
| --- | --- |
| Its name contains `[boxset]`, or it holds a `collection.xml` | A box set. If there is media in it, the box set contains that media. If not, it has the items that its `collection.xml` lists. It stays a box set without its last movie, until the folder is gone |
| It holds one movie, music video or home video, and no other media, also not further down | The folder of that video. A `poster.jpg` in it is about the video, and for a movie, `movie.nfo` and the year and IDs in the folder name are as well. Deleting the video deletes the folder. Extras do not count as other media, and neither do folders with other files, such as `Subtitles` |
| It is directly in the server's `data/playlists` folder | A playlist, whatever its name. `data/playlists` counts as a library that is part of every scan of all libraries. What is in these playlists comes from the database, not from their `playlist.xml` |

If a folder becomes something else, the unchanged files in it follow. For example, a folder with songs is an album, but it is an artist as soon as there is an album in it. Only a `ScanAll` scan notices that an `artist.nfo`, `tvshow.nfo` or `season.nfo` was deleted.

### Modes

A request has one of these modes:

| Mode | What is scanned |
| --- | --- |
| `ScanAll` | Every file in the requested libraries, changed or not |
| `ScanChanged` | Only new, changed and removed files in the requested libraries |
| `ScanPaths` | Only the given paths. The library monitor uses this for changed files |
| `EnrichMetadata` | No files. The given items get their metadata again |
| `EnrichImages` | No files. The given items get their images again |

A `ScanPaths` scan costs about as much as what is in the path, not as much as the library. It only reads the files in the path from the database, but all folders of the library, because a series can have been moved from anywhere. At the end, it only checks the names and collections of the items that it has changed or deleted. If it finds a new item, it also looks for extras that were there first, such as the trailer of a new movie.

### Files that can be a movie or an episode

In a library with mixed content, a name such as `8x10.mkv` can be that of a movie or of an episode. The scanner looks at these, in this order, until one is clearly ahead:

1. What the file is stored as, unless that was only a guess.
2. The name. `S01E01` is always an episode.
3. The other videos in the folder. Episodes rarely come alone. Other versions, parts and extras of the same video do not count.
4. The online providers of the library: whether they know a movie or a series with that name.

If it is still not clear, the file is stored as what is most likely. No metadata file is written for it, and each scan tries to decide again.

An episode outside of any series folder joins the folder with the name of its series, but only if there are episodes in it. A movie can have the same name.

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

### Watched state of deleted items

If an item is deleted, what users did with it is kept, such as the watched state. It goes to an item with the same user data key, such as another file of the same movie or episode. The scanner looks for one in this order:

1. The version that takes the place of a deleted one.
2. What is left in the same folder.
3. What the same scan has added anywhere.

Other copies do not get anything, because the user can have done something else with them. If there is no such item, the state is kept for one that is added later. Only the scheduled task that cleans up user data deletes it, if it is older than 90 days. That task has no trigger by default.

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

A refresh of something that is made from files goes through the scan queue:

| What is refreshed | What is queued |
| --- | --- |
| An item | `EnrichMetadata` |
| A folder, such as a series | A `ScanPaths` scan that looks for new files, then `EnrichMetadata` |
| The same after "Identify" | `EnrichMetadata`, then the `ScanPaths` scan. New files are then looked up with the IDs that the user has picked |
| A library | A scan of the whole library |

`EnrichMetadata` and `EnrichImages` do not look for files, so they can run next to a scan of the same library. "Identify" therefore does not wait for a scan. Two of them for the same library run one after the other.

Some things are not made from files, so no scan finds them: user views, channels, Live TV, and the libraries themselves. `IItemRefresher` refreshes one such item right away, with Stages 3 and 4. It does not wait for running scans. It also probes an item that is about to be played, because that cannot wait for a scan.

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

- `State` is `Idle`, `Waiting` (for another scan), `Stopping` or `Running`.
- Each scan has its mode, stage, percentage and start time. It also has the number of files found and identified, of items enriched and stored, and of post-processing jobs queued.
- The stages run at the same time for different items, so `Stage` is the furthest one that has started.
- An item is also `Running` while its whole library is scanned, even if nobody asked for a refresh of the item itself.
- Requests that overlap are merged. The result is shown as one scan.
- A finished scan is no longer listed.

## Settings

The settings are in `scanner.xml`, in the server's configuration folder. Create the file if it does not exist. Settings that are not in it keep their defaults. They can also be read and written through the API, at `/System/Configuration/scanner`. A `POST` replaces all of them, and whatever it leaves out gets its default.

A value of zero or less means the default.

| Setting | Default | What it limits |
| --- | --- | --- |
| `FileScanMaxDegreeOfParallelism` | 1 | Folders of one library that are listed at once. Libraries are scanned one after another |
| `IdentificationMaxDegreeOfParallelism` | 0 (number of processors) | Files that are identified at once |
| `EnrichmentMaxDegreeOfParallelism` | 4 | Items that get metadata at once, in all running scans together. This includes online searches for files that can be a movie or an episode |
| `MetadataProviderLimits` | none | Requests to single online providers, including those for lists of images and for the images themselves |
| `PersistenceMaxDegreeOfParallelism` | 1 | Nothing yet. All scans together write one transaction after the other |
| `PostProcessingMaxDegreeOfParallelism` | 1 | Post-processing jobs of all types together |
| `PostProcessingJobLimits` | 1 for each type | Post-processing jobs of single types |

When to change them:

- **Several disks:** raise `FileScanMaxDegreeOfParallelism` if the folders of a library are on different disks. On a single hard disk, a higher value usually makes the scan slower.
- **A provider rejects requests:** add a limit for that provider rather than lowering `EnrichmentMaxDegreeOfParallelism`, which slows down everything else too.
- **Faster post-processing:** raise `PostProcessingMaxDegreeOfParallelism`. To run several jobs of the same type at once, raise the limit of that type as well. This does not help while the jobs [wait for their time](#when-post-processing-runs).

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

`LibraryScanFanoutConcurrency` in the server's own configuration has no effect any more. It is only still there so that the API does not change. Use the settings above instead.

## When post-processing runs

No job starts while a scan is running. After that, it depends on the triggers of the scheduled task that does the same work:

| Trigger of the task | When the jobs run | Default of |
| --- | --- | --- |
| Interval | At any time | `Subtitles`, `Lyrics`, `AudioNormalization`, `MediaSegments` |
| Time of the day with a time limit | From then until the limit. A job that is still running then stops, and starts again the next time | `ChapterImages` (02:00, four hours) |
| Time of the day without a time limit, or the start of the server | When the task has started | `Trickplay` (03:00) |
| None | Only when somebody starts the task | `Keyframes` |

- If the library has `ExtractChapterImagesDuringLibraryScan` or `ExtractTrickplayImagesDuringLibraryScan` set, these jobs run right after the scan, whatever the trigger.
- Job types of plugins have no task and run at any time.
- Jobs only make what is missing. To make trickplay images again, refresh the item with `FullRefresh` and `regenerateTrickplay`. If the task has no trigger, this waits until somebody starts it.
- A job that fails is tried up to five times, after 5 minutes at first and then after four times as long each time. Then the scheduled task does not ask for it again for seven days.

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

Stage 2 also leaves out a video with the word `sample` anywhere in its name, such as `Movie-sample.mkv`, but only if there is another video in the folder. Alone, it is taken for a video with that word in its title. In a library with mixed content, the episodes in the folder of a series are always kept.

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

An administrator can get all rules, and the `.ignore` files of each library, from `GET /System/Scans/Exclusions`.

## Rules for the code

Each stage only does its own work. If a later stage needs to know something, the stage that finds it out puts it in its result. Architecture tests in `tests/Jellyfin.Scanner.Tests/Architecture` fail if one of these rules is broken:

| Rule | Because |
| --- | --- |
| A folder only uses those before it: `Configuration`, `Interception`, `Threading`, `Identity`, `FileScan`, `Identification`, `Aggregation`, `Enrichment`, `Persistence`, `PostProcessing`, `Orchestration` | A stage must not depend on what happens to its result |
| Each of these folders, except `PostProcessing`, only uses the services on its own list | It has to be visible what a stage can do. For example, only Stage 3 can ask online providers |
| Stages 1 to 3 do not write to the database | Two stages that write at the same time can overwrite each other |
| Stages do not start parallel work. `Orchestration` does that | Only it knows what else is running |
| Nothing uses `lock` or `Monitor` | Many threads read, and few write. Use a `ReaderWriterLockSlim` with the helpers in `Threading`, a concurrent collection, or a single owner |
| Stage 1 does not know the kind of media, neither from the type of the library nor from what is stored | It finds files. What they are is up to Stage 2, and for files next to them, such as subtitles, up to Stage 3. Stage 1 only knows whether images in the library are photos, and whether every folder in it is a playlist |
| Only Stage 2 tells from a name or extension what a file is. Stages 3 to 5 do not use its classes | A stage that works it out again can come to another result, or forget some of the files |
| Stages 1 and 2 do not create items | Stage 2.5 does that |
| `Orchestration` does not make plans or use the database. It only announces the start and end of a scan to it, and has the libraries themselves updated | It passes on what the stages return |
| Only `Identity` creates IDs, and nothing compares items with `BaseItem.Equals` | See [How items are recognised](#how-items-are-recognised) |
| Items only get into the cache of the library manager when they are saved | See [Items that are not saved yet](#items-that-are-not-saved-yet) |

Some rules have a few exceptions. They are listed in `StageIsolationTests`, each with its reason.

If a folder needs a new service, a test fails until the service is added to its list in `ScannerArchitectureRules.Services.cs`. Only add it if the folder needs it for its own work. Some methods of `ILibraryManager` create items although their name does not say so, such as `GetNamedView`. That is why each method of `ILibraryManager` and `IProviderManager` has to be on the list as well.

The tests read the compiled code. They do not see a task that is started and never awaited, or a write that is hidden in an extension method or behind an allowed service. For the latter, `StageWriteTests` runs Stages 1 to 3 on several libraries and checks that the database stays the same.

What a scan finds is only written by the `PersistenceExecutor` of Stage 4. These write something else, and do it themselves:

| Class | What it writes |
| --- | --- |
| `LibraryFolderUpdater` | The libraries, before a scan starts. Everything in a scan refers to them |
| `CollectionAggregator` | Automatic collections, through the collection manager |
| `TmdbMissingEpisodeAggregator` | Missing episodes. A scheduled task uses the same code without a scan |
| `MetadataSaveQueue` | The date of an item after its metadata file was written |
| `JobStore` | The queue of the post-processing jobs |
| Handlers of Stage 5 | Their own results |

The two aggregators run at the end of a scan, while no other scan can write.

### Items that are not saved yet

An episode gets its series from `ILibraryManager.GetItemById`, and so do many providers. During a scan, that series may not be in the database yet. The cache of the library manager is not the place for it: the whole server uses that cache, so everybody could see and save the series, even after a scan that was cancelled.

Instead, a stage connects the library manager with the cache of the scan, `FileScanScope`, while it calls entities, providers or plugins:

1. `AddItems` adds what they have to find.
2. `Connect` lets `GetItemById` find it, for the caller and everything it calls, until the result is disposed. Nobody else sees it, such as a web request at the same time.
3. `ReleaseItems` takes it out once that part of the library is written. Somebody else can change it from then on.

Only `EnrichmentRunner` and `PlanWriter` do this. The cache is not connected while a plan is written and its events are raised, because their listeners have to get what is stored.

### Files that are only read once

Listing folders and opening files is slow on a network share. So a stage passes on what it has read, and the next ones do not read it again:

| What | Read by | Where the next stages get it |
| --- | --- | --- |
| What is in a folder | Stage 1 | `ScanContext.DirectoryService` |
| Size and dates of a file | Stage 1 | `ScannedFile`. For other versions and parts of a video, Stage 2 copies them to `ParsedVideoFile` |
| Tags of a song, text of an NFO file | Stage 2 | `FileScanScope`, with `TakeContentFromCurrent` |

Keep these in mind when you use them:

- `DirectoryService` lists a folder that does not exist as an empty one. Ask the file system before you conclude that something is gone. Otherwise a network share that drops out during a scan loses its items.
- Store the size and dates that a file had before it was read. If it changes in the meantime, for example because it is still being copied, only the old ones let the next scan notice that.
- There is not always room for the tags and texts: all of them together can take 32 MB. Always be able to open the file yourself. `TakeContentFromCurrent` also takes the content out, so only the first caller gets it.
- Call `CheckContentOfCurrent` with the current date of the file before you take its content. If somebody has edited the file since Stage 2 read it, the content is dropped.

What nobody has taken is released once the library is stored.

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

An `IFileScanProvider` should set these for each file it finds. They are in the listing of the folder anyway:

| Property | If it is missing |
| --- | --- |
| `Size`, `LastModifiedUtc` | The file counts as changed in every scan, so it is identified and gets its metadata again each time |
| `CreatedUtc` | The file system is asked again for each new file |

An `IFileClassificationProvider` returns one of these for a file:

| Result | Meaning |
| --- | --- |
| `null` | It does not know the file, and the next one is asked |
| One or more candidates | What the file can be. The next one is asked as well, unless `IsConclusive` is set. If no candidate is clearly ahead at the end, [Stage 3 decides](#files-that-can-be-a-movie-or-an-episode) |
| `IdentificationResult.NotAnItem` | The file belongs to another one, such as the second part of a movie. An item that it already has is not deleted because of that |
| `IdentificationResult.Excluded` | The file does not belong in the library, such as a sample. An item that it already has is deleted |

About interceptors:

- They run in the order of `Order`, and each sees the changes of those before it.
- If one fails, the error is logged and the scan goes on without its change.
- The first two can return `null` to leave a file out of the scan. If the file is already in the library, its item stays as it is.
- An `IIdentificationInterceptor` that adds a candidate has to set its `VideoType`, `IsoType` and `IsShortcut` as well. If the candidate has versions or parts, it has to describe them in `OtherFiles`. For the candidates of classifiers, the scanner works all of this out from the paths.
- `IEnrichmentInterceptor` has to set `MetadataChanged` or `ImagesChanged` after a change. Otherwise the item may not be stored.
- `IPersistenceInterceptor` gets the stored version of an item in `Previous` if the plan updates or moves it. It must not change that one.
- They are called for many items at once, so they must be thread safe, and the scan waits for them.

The scanner creates all of these, so a class that needs `ILibraryScanner` has to ask for `Lazy<ILibraryScanner>`.

To run something after a scan, implement `IScanAggregator.CompleteScanAsync`:

- It is called once everything is stored, in the order of `Order`. If one aggregator fails, the others still run.
- It can return a plan with changes to the library, or `null`.
- It can refresh single items with `IProviderManager.RefreshSingleItem`.
- It is also called after `ScanPaths` scans, which run whenever the library monitor finds a change. To leave those out, check `result.Request.Mode`. If it has to run then too, only look at what the scan has changed. `AggregateSubtreeAsync` gets every plan for that. Going through the whole library would take longer than the scan.
- The next scan of the same library waits for it. Slow work on single items belongs in an `IPostProcessingJobHandler`.

`LibraryPosterAggregator` and `DatabaseStatisticsAggregator` in `Emby.Server.Implementations` are short examples.

An `IPostProcessingJobHandler` can have a job type of its own. Queue its jobs with `IPostProcessingQueue.EnqueueAsync`. If `ReplaceExisting` is set, somebody has asked to make again what is already there.

### Metadata, image and NFO providers

Existing providers keep working without changes, unless they expect the item in the database. A provider is asked before a new item is stored, so `ILibraryManager.GetItemById` does not find it yet. It does find what the item is in, such as its series and season, but only until the provider returns. Work that goes on after that only finds what is stored.

`ItemLookupInfo.IsAutomated` is always `true`, also if somebody has started the refresh.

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
| `ILibraryManager.ResolvePath`, `ResolvePaths`, `ResolveAlternateVersion`, `FindExtras` | `ILibraryManager.FindByPath` for stored items, `ILibraryScanner.QueueScan` with the mode `ScanPaths` for new ones |
| `ILibraryManager.IgnoreFile`, `ClearIgnoreRuleCache` | Nothing. Rules are read again for each scan |
| `ILibraryManager.NormalizeRootPathList` | Nothing. The scanner works out the folders of a library itself |
| `ILibraryManager.DeleteOrphanedCredits`, `IPeopleRepository.DeleteOrphanedCredits` | Nothing. A credit is deleted together with its last use |
| `BaseItem.RefreshMetadata` | `IProviderManager.RefreshSingleItem` |
| `BaseItem.ChangedExternally` | `IProviderManager.QueueRefresh`, which it called |
| `BaseItem.ReattachUserDataAsync` | `ILibraryManager.ReattachUserDataAsync` |
| `BaseItem.SupportsOwnedItems`, `SearchesContainingFolderForExtras`, `GetOwnedVersionIds`, `GetOwnerIdForExtra`, `RefreshedOwnedItems`, `RefreshMetadataForOwnedItem`, `RefreshMetadataForOwnedVideo` | Nothing. A scan stores extras and versions together with the item they belong to. An `IFileClassificationProvider` decides what is an extra |
| `Folder.ValidateChildren`, `ValidateChildrenInternal` | `ILibraryScanner.QueueScan` with the mode `ScanPaths` |
| `Folder.GetNonCachedChildren`, `SupportsShortcutChildren`, `RefreshLinkedChildren`, `BaseItem.GetFileSystemChildren` | `IFileScanProvider` to find files, `IContainerResolver` for the folders they are in |
| `Folder.ReleaseCachedChildren` | Nothing. A scan does not load the children of folders |
| `Folder.LimitedConcurrencyLibraryScheduler`, `ILimitedConcurrencyLibraryScheduler`, `LimitedConcurrencyLibraryScheduler` | The `MaxDegreeOfParallelism` [settings](#settings) of the stages |
| `FileData` | `IDirectoryService` |
| `ProbeProvider.FetchAsync`, `FetchVideoInfo`, `FetchAudioInfo` | `ProbeProvider.ProbeAsync` with an `IProbeResultSink`, which gets the streams, chapters, attachments and people. Nothing is written to the database |
| `LinkedChildComparer` | Nothing |

These are still there, but have other parameters:

| Member | Now |
| --- | --- |
| `ILibraryManager.ValidateTopLibraryFolders` | Without `removeRoot`. A library whose folder is gone is always removed |
| `ProbeProvider` | The constructor is without the managers and repositories for chapters, subtitles, attachments and streams. The class is no longer an `ICustomMetadataProvider` |
| `ILibraryManager.AddParts`, `IProviderManager.AddParts` | Without resolvers, ignore rules, post-scan tasks and metadata services. Only the server calls them |

`ILibraryManager` and `IItemRepository` have new members, which a plugin class that implements one of them has to add.
