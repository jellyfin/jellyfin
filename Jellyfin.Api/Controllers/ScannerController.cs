using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.Models.ScannerDtos;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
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
[Route("System")]
[Authorize]
public class ScannerController : BaseJellyfinApiController
{
    private readonly ILibraryManager _libraryManager;
    private readonly IEnumerable<IScanIgnoreRule> _ignoreRules;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScannerController"/> class.
    /// </summary>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="ignoreRules">The scan ignore rules.</param>
    /// <param name="configurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    public ScannerController(
        ILibraryManager libraryManager,
        IEnumerable<IScanIgnoreRule> ignoreRules,
        IServerConfigurationManager configurationManager)
    {
        _libraryManager = libraryManager;
        _ignoreRules = ignoreRules;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Gets the rules and patterns that exclude files and folders from library scans.
    /// </summary>
    /// <response code="200">Scan exclusions retrieved.</response>
    /// <returns>The global rules and the exclusions configured per library.</returns>
    [HttpGet("Scans/Exclusions")]
    [Authorize(Policy = Policies.RequiresElevation)]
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

    /// <summary>
    /// Gets library scanner configuration.
    /// </summary>
    /// <response code="200">Library scanner configuration returned.</response>
    /// <returns>Library scanner configuration.</returns>
    [HttpGet("Configuration/Scanner")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ScannerOptionsDto> GetScannerConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<ScannerOptions>("scanner"));
    }

    /// <summary>
    /// Updates library scanner configuration.
    /// </summary>
    /// <param name="configuration">Library scanner configuration.</param>
    /// <response code="204">Library scanner configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/Scanner")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateScannerConfiguration([FromBody, Required] ScannerOptionsDto configuration)
    {
        _configurationManager.SaveConfiguration("scanner", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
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
            .Select(ConfigurationMapper.MapToDto)
            .ToList();

        return new LibraryScanExclusionsDto
        {
            LibraryId = libraryId,
            LibraryName = library.Name ?? string.Empty,
            Exclusions = exclusions
        };
    }
}
