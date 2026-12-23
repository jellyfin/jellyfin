using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.FileScan.Ignore;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Runs all file scan providers for a root, and holds those of plugins to the exclusions and to the part of the root that is
/// scanned.
/// </summary>
internal sealed class FileWalker
{
    private readonly IReadOnlyList<IFileScanProvider> _providers;
    private readonly ScanIgnoreRuleSet _ignoreRules;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<FileWalker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileWalker"/> class.
    /// </summary>
    /// <param name="providers">The providers.</param>
    /// <param name="ignoreRules">The exclusions.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public FileWalker(IEnumerable<IFileScanProvider> providers, ScanIgnoreRuleSet ignoreRules, IFileSystem fileSystem, ILogger<FileWalker> logger)
    {
        // That of the server first. It knows most about a file.
        _providers = providers.OrderBy(p => p is FileSystemScanProvider ? 0 : 1).ToList();
        _ignoreRules = ignoreRules;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Finds the files.
    /// </summary>
    /// <param name="context">The context of the root.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files, each once.</returns>
    public async IAsyncEnumerable<ScannedFile> WalkAsync(ScanContext context, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var paths = _providers.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
        foreach (var provider in _providers)
        {
            var enumerator = provider.ScanAsync(context.Root, context, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (enumerator.ConfigureAwait(false))
            {
                while (true)
                {
                    try
                    {
                        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }
                    }
#pragma warning disable CA1031 // A broken plugin must not stop the scan.
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
                    {
                        // What it did not find is not gone.
                        _logger.LogError(ex, "{Provider} failed for {Path}, leaving what was not found as it is", provider.Name, context.Root.Path);
                        context.MarkIncomplete(context.Root.Path);
                        break;
                    }

                    var file = enumerator.Current;
                    if (paths?.Add(file.Path) != false && (provider is FileSystemScanProvider || IsIncluded(file, context)))
                    {
                        yield return file;
                    }
                }
            }
        }
    }

    private bool IsIncluded(ScannedFile file, ScanContext context)
    {
        var root = context.Root;
        if (root.StartPath is { } start
            && !_fileSystem.AreEqual(start, file.Path)
            && !(root.IsRecursive ? _fileSystem.ContainsSubPath(start, file.Path) : _fileSystem.AreEqual(start, Path.GetDirectoryName(file.Path) ?? string.Empty)))
        {
            return false;
        }

        var isDirectory = file.IsDirectory;
        for (var path = file.Path; !string.IsNullOrEmpty(path) && _fileSystem.ContainsSubPath(root.Path, path); path = Path.GetDirectoryName(path))
        {
            if (_ignoreRules.ShouldIgnore(new FileSystemMetadata { FullName = path, Name = Path.GetFileName(path), IsDirectory = isDirectory, Exists = true }, context))
            {
                return false;
            }

            isDirectory = true;
        }

        return true;
    }
}
