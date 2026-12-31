using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.FileScan.Ignore;

/// <summary>
/// All registered <see cref="IScanIgnoreRule"/>s, evaluated as one.
/// </summary>
internal sealed class ScanIgnoreRuleSet
{
    private readonly IScanIgnoreRule[] _rules;
    private readonly ILogger<ScanIgnoreRuleSet> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanIgnoreRuleSet"/> class.
    /// </summary>
    /// <param name="rules">The rules.</param>
    /// <param name="logger">The logger.</param>
    public ScanIgnoreRuleSet(IEnumerable<IScanIgnoreRule> rules, ILogger<ScanIgnoreRuleSet> logger)
    {
        _rules = rules.ToArray();
        _logger = logger;
    }

    /// <summary>
    /// Checks whether any rule excludes a path.
    /// </summary>
    /// <param name="fileInfo">The file or folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if the path is excluded.</returns>
    public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context)
    {
        foreach (var rule in _rules)
        {
            try
            {
                if (rule.ShouldIgnore(fileInfo, context))
                {
                    _logger.LogDebug("Excluded by {Rule}: {Path}", rule.Name, fileInfo.FullName);
                    return true;
                }
            }
            catch (OperationCanceledException ex)
            {
                // Rules cannot be cancelled, so this is a timeout or the like. Nobody must think that the scan was cancelled.
                throw new InvalidOperationException($"The ignore rule {rule.Name} failed for {fileInfo.FullName}", ex);
            }
        }

        return false;
    }
}
