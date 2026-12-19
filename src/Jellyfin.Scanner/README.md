# Jellyfin.Scanner

The staged library scanner. It finds the media files of a library, works out what they are, gets their metadata, and stores the result.

It is **experimental and off by default**. The legacy scanner runs unless you enable this one.

- [Enabling it](#enabling-it)
- [How a scan works](#how-a-scan-works)
- [Parallelism](#parallelism)
- [Excluding files and folders](#excluding-files-and-folders)
- [Extending it from a plugin](#extending-it-from-a-plugin)
- [Deprecated plugin interfaces](#deprecated-plugin-interfaces)

## Enabling it

Set `UseNewScanner` to `true` in `scanner.xml`, in the server's configuration folder, and restart the server. Create the file if it does not exist:

```xml
<?xml version="1.0" encoding="utf-8"?>
<ScannerOptions>
  <UseNewScanner>true</UseNewScanner>
</ScannerOptions>
```

Settings that are not in the file keep their defaults. The same settings can be read and written without a restart through the API, at `/System/Configuration/scanner`. A `POST` replaces all of them, so send the complete object.

While the scanner is enabled, the server logs a warning at startup. To go back to the legacy scanner, set `UseNewScanner` to `false`.

The setting applies to scheduled and manual library scans, changes reported by the library monitor, and metadata refreshes. Some things are refreshed the legacy way even when it is on: user views, channels, Live TV, and the name and images of a library itself.

## How a scan works

| Stage | What it does | Folder |
| --- | --- | --- |
| 1. File scan | Lists the files, leaves out the excluded ones, and compares the rest with what is stored | `FileScan` |
| 2. Identification | Decides what each file is, such as a movie, an episode or a subtitle | `Identification` |
| 2.5. Aggregation | Builds the items and the containers they belong to, such as series, seasons and albums | `Aggregation` |
| 3. Enrichment | Reads NFO files and media streams, and asks metadata and image providers | `Enrichment` |
| 4. Persistence | Plans all database changes of a part of the library and writes them in one go | `Persistence` |
| 5. Post-processing | Runs slow work such as trickplay images from a queue that survives a restart | `PostProcessing` |

`Orchestration` connects the stages. It also queues scan requests, so that each library is only scanned once at a time.

A request has one of these modes:

| Mode | What is scanned |
| --- | --- |
| `Full` | Every file in the requested libraries, changed or not |
| `Incremental` | Only new, changed and removed files in the requested libraries |
| `Path` | Only the given paths |
| `MetadataOnly` | No files. The given items get their metadata again |
| `ImagesOnly` | No files. The given items get their images again |

## Parallelism

These settings are in `scanner.xml` too. A value of zero or less means the default.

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
<ScannerOptions>
  <UseNewScanner>true</UseNewScanner>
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

One more setting matters during a scan. `KeepLibraryMonitorRunning` (default `true`) keeps watching for file changes while a scan runs. Set it to `false` if a network share cannot handle both at once. The legacy scanner always stops the monitor.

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

Changes to the file apply from the next scan.

```gitignore
# Folders named "Unsorted"
Unsorted/
# All ISO images
*.iso
```

## Extending it from a plugin

Implement one of these interfaces from `MediaBrowser.Controller.Scanning` in a public class. The server finds it and creates one instance, with its dependencies injected.

| Interface | Use it to |
| --- | --- |
| `IFileScanProvider` | Find files |
| `IScanIgnoreRule` | Exclude files and folders |
| `IFileClassificationProvider` | Decide what a file is |
| `IContainerResolver` | Describe a container such as a series or an album |
| `IMetadataEnricher` | Add metadata to an item before it is stored |
| `IScanAggregator` | Change what is stored about a whole library |
| `IPostProcessingJobHandler` | Do slow work on single items after they are stored |

Existing metadata, image and NFO providers keep working without changes.

## Deprecated plugin interfaces

| Interface | With the new scanner | Use instead |
| --- | --- | --- |
| `IItemResolver`, `IMultiItemResolver`, `ItemResolver<T>` | Not used for media files | `IFileClassificationProvider`, and `IContainerResolver` for containers |
| `ILibraryPostScanTask` | Still runs after each full or incremental scan, if it comes from a plugin | `IPostProcessingJobHandler` for single items, `IScanAggregator` for a whole library |
| `IResolverIgnoreRule` | Still applies | `IScanIgnoreRule` |

The resolver interfaces will be removed together with the legacy scanner. Plugins that use them should move to the replacements before that.
