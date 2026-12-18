using System.IO;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan.Ignore;

/// <summary>
/// Lets an <see cref="IResolverIgnoreRule"/> from a plugin take part in the new scanner.
/// </summary>
/// <remarks>
/// The parent handed to the plugin rule is a plain <see cref="Folder"/> that only has a path and a name: no item
/// exists yet at this point of the scan.
/// </remarks>
internal sealed class LegacyIgnoreRuleAdapter : IScanIgnoreRule
{
    private readonly IResolverIgnoreRule _rule;

    /// <summary>
    /// Initializes a new instance of the <see cref="LegacyIgnoreRuleAdapter"/> class.
    /// </summary>
    /// <param name="rule">The plugin rule.</param>
    public LegacyIgnoreRuleAdapter(IResolverIgnoreRule rule)
    {
        _rule = rule;
    }

    /// <inheritdoc />
    public string Name => _rule.GetType().FullName ?? _rule.GetType().Name;

    /// <inheritdoc />
    public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context)
    {
        var parentPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fileInfo.FullName));
        var parent = string.IsNullOrEmpty(parentPath)
            ? null
            : new Folder { Path = parentPath, Name = Path.GetFileName(parentPath) };

        return _rule.ShouldIgnore(fileInfo, parent);
    }
}
