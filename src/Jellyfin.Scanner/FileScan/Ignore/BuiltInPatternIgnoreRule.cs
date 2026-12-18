using System;
using System.Collections.Generic;
using DotNet.Globbing;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan.Ignore;

/// <summary>
/// Excludes files and folders that are never media: samples, hidden files, trickplay images, and the working
/// folders of NAS systems and other tools.
/// </summary>
/// <remarks>
/// The legacy <c>CoreResolutionIgnoreRule</c> also ignores extras folders and theme songs, because the legacy
/// scanner lists those folders a second time to find extras. This scanner sees every file once, so they are not
/// excluded here; identification links them to their owner.
/// </remarks>
internal sealed class BuiltInPatternIgnoreRule : IScanIgnoreRule
{
    private static readonly string[] _patterns =
    [
        "**/small.jpg",
        "**/albumart.jpg",

        // We have neither non-greedy matching or character group repetitions, working around that here.
        // https://github.com/dazinator/DotNet.Glob#patterns
        // .*/sample\..{1,5}
        "**/sample.?",
        "**/sample.??",
        "**/sample.???", // Matches sample.mkv
        "**/sample.????", // Matches sample.webm
        "**/sample.?????",
        "**/*.sample.?",
        "**/*.sample.??",
        "**/*.sample.???",
        "**/*.sample.????",
        "**/*.sample.?????",
        "**/sample/*",

        // Avoid adding Hungarian sample files
        // https://github.com/jellyfin/jellyfin/issues/16237
        "**/minta.?",
        "**/minta.??",
        "**/minta.???", // Matches minta.mkv
        "**/minta.????", // Matches minta.webm
        "**/minta.?????",
        "**/*.minta.?",
        "**/*.minta.??",
        "**/*.minta.???",
        "**/*.minta.????",
        "**/*.minta.?????",
        "**/minta/*",

        // Directories
        "**/metadata/**",
        "**/metadata",
        "**/ps3_update/**",
        "**/ps3_update",
        "**/ps3_vprm/**",
        "**/ps3_vprm",
        "**/extrafanart/**",
        "**/extrafanart",
        "**/extrathumbs/**",
        "**/extrathumbs",
        "**/.actors/**",
        "**/.actors",
        "**/.wd_tv/**",
        "**/.wd_tv",
        "**/lost+found/**",
        "**/lost+found",
        "**/subs/**",
        "**/subs",
        "**/.snapshots/**",
        "**/.snapshots",
        "**/.snapshot/**",
        "**/.snapshot",

        // Trickplay files
        "**/*.trickplay",
        "**/*.trickplay/**",

        // WMC temp recording directories that will constantly be written to
        "**/TempRec/**",
        "**/TempRec",
        "**/TempSBE/**",
        "**/TempSBE",

        // Synology
        "**/eaDir/**",
        "**/eaDir",
        "**/@eaDir/**",
        "**/@eaDir",
        "**/#recycle/**",
        "**/#recycle",

        // Qnap
        "**/@Recycle/**",
        "**/@Recycle",
        "**/.@__thumb/**",
        "**/.@__thumb",
        "**/$RECYCLE.BIN/**",
        "**/$RECYCLE.BIN",
        "**/System Volume Information/**",
        "**/System Volume Information",
        "**/.grab/**",
        "**/.grab",

        // Unix hidden files
        "**/.*",

        // Mac - if you ever remove the above.
        // "**/._*",
        // "**/.DS_Store",

        // thumbs.db
        "**/thumbs.db",

        // bts sync files
        "**/*.bts",
        "**/*.sync",

        // zfs
        "**/.zfs/**",
        "**/.zfs"
    ];

    private static readonly GlobOptions _globOptions = new()
    {
        Evaluation =
        {
            CaseInsensitive = true
        }
    };

    private static readonly Glob[] _globs = Array.ConvertAll(_patterns, p => Glob.Parse(p, _globOptions));

    private readonly IServerApplicationPaths _applicationPaths;

    /// <summary>
    /// Initializes a new instance of the <see cref="BuiltInPatternIgnoreRule"/> class.
    /// </summary>
    /// <param name="applicationPaths">The server application paths.</param>
    public BuiltInPatternIgnoreRule(IServerApplicationPaths applicationPaths)
    {
        _applicationPaths = applicationPaths;
    }

    /// <inheritdoc />
    public string Name => "Built-in patterns";

    /// <inheritdoc />
    public IReadOnlyList<string> Patterns => _patterns;

    /// <inheritdoc />
    public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context)
    {
        // The server's own folders may live below a path that matches a pattern.
        if (fileInfo.FullName.StartsWith(_applicationPaths.RootFolderPath, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var glob in _globs)
        {
            if (glob.IsMatch(fileInfo.FullName))
            {
                return true;
            }
        }

        return false;
    }
}
