using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Api.Models.ScannerDtos;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The library scanner controller.
/// </summary>
[Authorize(Policy = Policies.RequiresElevation)]
[Route("System/Scans")]
public class ScannerController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IEnumerable<IScanIgnoreRule> _ignoreRules;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScannerController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="ignoreRules">The scan ignore rules.</param>
    public ScannerController(ILibraryManager libraryManager, IEnumerable<IScanIgnoreRule> ignoreRules)
    {
        _libraryManager = libraryManager;
        _ignoreRules = ignoreRules;
    }

    /// <summary>
    /// Gets the rules and patterns that exclude files and folders from library scans.
    /// </summary>
    /// <response code="200">Scan exclusions retrieved.</response>
    /// <returns>The global rules and the exclusions configured per library.</returns>
    [HttpGet("Exclusions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ScanExclusionsDto> GetScanExclusions()
    {
        return new ScanExclusionsDto
        {
            Rules = _ignoreRules
                .Select(rule => new ScanIgnoreRuleDto { Name = rule.Name, Patterns = rule.Patterns })
                .ToList(),
            Libraries = _libraryManager.GetVirtualFolders().Select(GetLibraryExclusions).ToList()
        };
    }

    private LibraryScanExclusionsDto GetLibraryExclusions(VirtualFolderInfo library)
    {
        // The ID is missing until the library has been loaded for the first time.
        _ = Guid.TryParse(library.ItemId, out var libraryId);

        var exclusions = (library.Locations ?? [])
            .Select(path => new LibraryScanRoot
            {
                LibraryId = libraryId,
                Path = path,
                LibraryOptions = library.LibraryOptions ?? new LibraryOptions()
            })
            .SelectMany(root => _ignoreRules.SelectMany(rule => rule.GetLibraryExclusions(root)))
            .DistinctBy(exclusion => exclusion.SourcePath)
            .ToList();

        return new LibraryScanExclusionsDto
        {
            LibraryId = libraryId,
            LibraryName = library.Name ?? string.Empty,
            Exclusions = exclusions
        };
    }
}
