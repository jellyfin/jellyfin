using System.ComponentModel.DataAnnotations;
using Jellyfin.Api.Helpers;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Branding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Configuration Controller.
/// </summary>
[Route("System")]
[Authorize]
[Tags("System")]
public class ConfigurationController : BaseJellyfinApiController
{
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationController"/> class.
    /// </summary>
    /// <param name="configurationManager">Instance of the <see cref="IServerConfigurationManager"/> interface.</param>
    public ConfigurationController(IServerConfigurationManager configurationManager)
    {
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Gets application configuration.
    /// </summary>
    /// <response code="200">Application configuration returned.</response>
    /// <returns>Application configuration.</returns>
    [HttpGet("Configuration")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ServerConfigurationDto> GetConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.Configuration);
    }

    /// <summary>
    /// Updates application configuration.
    /// </summary>
    /// <param name="configuration">Configuration.</param>
    /// <response code="204">Configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateConfiguration([FromBody, Required] ServerConfigurationDto configuration)
    {
        _configurationManager.ReplaceConfiguration(ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
    }

    /// <summary>
    /// Gets a default MetadataOptions object.
    /// </summary>
    /// <response code="200">Metadata options returned.</response>
    /// <returns>Default MetadataOptions.</returns>
    [HttpGet("Configuration/MetadataOptions/Default")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MetadataOptions> GetDefaultMetadataOptions()
    {
        return new MetadataOptions();
    }

    /// <summary>
    /// Gets encoding configuration.
    /// </summary>
    /// <response code="200">Encoding configuration returned.</response>
    /// <returns>Encoding configuration.</returns>
    [HttpGet("Configuration/Encoding")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<EncodingOptionsDto> GetEncodingConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<EncodingOptions>("encoding"));
    }

    /// <summary>
    /// Updates encoding configuration.
    /// </summary>
    /// <param name="configuration">Encoding configuration.</param>
    /// <response code="204">Encoding configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/Encoding")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateEncodingConfiguration([FromBody, Required] EncodingOptionsDto configuration)
    {
        _configurationManager.SaveConfiguration("encoding", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
    }

    /// <summary>
    /// Gets network configuration.
    /// </summary>
    /// <response code="200">Network configuration returned.</response>
    /// <returns>Network configuration.</returns>
    [HttpGet("Configuration/Network")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<NetworkConfigurationDto> GetNetworkConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<NetworkConfiguration>("network"));
    }

    /// <summary>
    /// Updates network configuration.
    /// </summary>
    /// <param name="configuration">Network configuration.</param>
    /// <response code="204">Network configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/Network")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateNetworkConfiguration([FromBody, Required] NetworkConfigurationDto configuration)
    {
        _configurationManager.SaveConfiguration("network", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
    }

    /// <summary>
    /// Gets metadata configuration.
    /// </summary>
    /// <response code="200">Metadata configuration returned.</response>
    /// <returns>Metadata configuration.</returns>
    [HttpGet("Configuration/Metadata")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MetadataConfigurationDto> GetMetadataConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<MetadataConfiguration>("metadata"));
    }

    /// <summary>
    /// Updates metadata configuration.
    /// </summary>
    /// <param name="configuration">Metadata configuration.</param>
    /// <response code="204">Metadata configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/Metadata")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateMetadataConfiguration([FromBody, Required] MetadataConfigurationDto configuration)
    {
        _configurationManager.SaveConfiguration("metadata", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
    }

    /// <summary>
    /// Gets XBMC metadata configuration.
    /// </summary>
    /// <response code="200">XBMC metadata configuration returned.</response>
    /// <returns>XBMC metadata configuration.</returns>
    [HttpGet("Configuration/XbmcMetadata")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<XbmcMetadataOptionsDto> GetXbmcMetadataConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<XbmcMetadataOptions>("xbmcmetadata"));
    }

    /// <summary>
    /// Updates XBMC metadata configuration.
    /// </summary>
    /// <param name="configuration">XBMC metadata configuration.</param>
    /// <response code="204">XBMC metadata configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/XbmcMetadata")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateXbmcMetadataConfiguration([FromBody, Required] XbmcMetadataOptionsDto configuration)
    {
        _configurationManager.SaveConfiguration("xbmcmetadata", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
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

    /// <summary>
    /// Gets live TV configuration.
    /// </summary>
    /// <response code="200">Live TV configuration returned.</response>
    /// <returns>Live TV configuration.</returns>
    [HttpGet("Configuration/LiveTv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<LiveTvOptionsDto> GetLiveTvConfiguration()
    {
        return ConfigurationMapper.MapToDto(_configurationManager.GetConfiguration<LiveTvOptions>("livetv"));
    }

    /// <summary>
    /// Updates live TV configuration.
    /// </summary>
    /// <param name="configuration">Live TV configuration.</param>
    /// <response code="204">Live TV configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/LiveTv")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateLiveTvConfiguration([FromBody, Required] LiveTvOptionsDto configuration)
    {
        _configurationManager.SaveConfiguration("livetv", ConfigurationMapper.MapToInternal(configuration));
        return NoContent();
    }

    /// <summary>
    /// Gets branding configuration.
    /// </summary>
    /// <response code="200">Branding configuration returned.</response>
    /// <returns>An <see cref="OkResult"/> containing the branding configuration.</returns>
    [HttpGet("Configuration/Branding")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<BrandingOptionsDto> GetBrandingConfiguration()
    {
        var brandingOptions = _configurationManager.GetConfiguration<BrandingOptions>("branding");

        var brandingOptionsDto = new BrandingOptionsDto
        {
            LoginDisclaimer = brandingOptions.LoginDisclaimer,
            CustomCss = brandingOptions.CustomCss,
            SplashscreenEnabled = brandingOptions.SplashscreenEnabled
        };

        return brandingOptionsDto;
    }

    /// <summary>
    /// Updates branding configuration.
    /// </summary>
    /// <param name="configuration">Branding configuration.</param>
    /// <response code="204">Branding configuration updated.</response>
    /// <returns>Update status.</returns>
    [HttpPost("Configuration/Branding")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UpdateBrandingConfiguration([FromBody, Required] BrandingOptionsDto configuration)
    {
        // Get the current branding configuration to preserve SplashscreenLocation
        var currentBranding = _configurationManager.GetConfiguration<BrandingOptions>("branding");

        // Update only the properties from BrandingOptionsDto
        currentBranding.LoginDisclaimer = configuration.LoginDisclaimer;
        currentBranding.CustomCss = configuration.CustomCss;
        currentBranding.SplashscreenEnabled = configuration.SplashscreenEnabled;

        _configurationManager.SaveConfiguration("branding", currentBranding);

        return NoContent();
    }
}
