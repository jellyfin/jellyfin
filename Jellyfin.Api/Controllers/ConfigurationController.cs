using System.ComponentModel.DataAnnotations;
using Jellyfin.Api.Helpers;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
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
    private readonly IWritableOptions<ServerConfiguration> _serverConfig;
    private readonly IWritableOptions<EncodingOptions> _encodingOptions;
    private readonly IWritableOptions<NetworkConfiguration> _networkOptions;
    private readonly IWritableOptions<MetadataConfiguration> _metadataOptions;
    private readonly IWritableOptions<XbmcMetadataOptions> _xbmcMetadataOptions;
    private readonly IWritableOptions<LiveTvOptions> _liveTvOptions;
    private readonly IWritableOptions<BrandingOptions> _brandingOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationController"/> class.
    /// </summary>
    /// <param name="serverConfig">Instance of the <see cref="IWritableOptions{ServerConfiguration}"/> interface.</param>
    /// <param name="encodingOptions">Instance of the <see cref="IWritableOptions{EncodingOptions}"/> interface.</param>
    /// <param name="networkOptions">Instance of the <see cref="IWritableOptions{NetworkConfiguration}"/> interface.</param>
    /// <param name="metadataOptions">Instance of the <see cref="IWritableOptions{MetadataConfiguration}"/> interface.</param>
    /// <param name="xbmcMetadataOptions">Instance of the <see cref="IWritableOptions{XbmcMetadataOptions}"/> interface.</param>
    /// <param name="liveTvOptions">Instance of the <see cref="IWritableOptions{LiveTvOptions}"/> interface.</param>
    /// <param name="brandingOptions">Instance of the <see cref="IWritableOptions{BrandingOptions}"/> interface.</param>
    public ConfigurationController(
        IWritableOptions<ServerConfiguration> serverConfig,
        IWritableOptions<EncodingOptions> encodingOptions,
        IWritableOptions<NetworkConfiguration> networkOptions,
        IWritableOptions<MetadataConfiguration> metadataOptions,
        IWritableOptions<XbmcMetadataOptions> xbmcMetadataOptions,
        IWritableOptions<LiveTvOptions> liveTvOptions,
        IWritableOptions<BrandingOptions> brandingOptions)
    {
        _serverConfig = serverConfig;
        _encodingOptions = encodingOptions;
        _networkOptions = networkOptions;
        _metadataOptions = metadataOptions;
        _xbmcMetadataOptions = xbmcMetadataOptions;
        _liveTvOptions = liveTvOptions;
        _brandingOptions = brandingOptions;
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
        return ConfigurationMapper.MapToDto(_serverConfig.Value);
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
        Replace(_serverConfig, ConfigurationMapper.MapToInternal(configuration));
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
        return ConfigurationMapper.MapToDto(_encodingOptions.Value);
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
        Replace(_encodingOptions, ConfigurationMapper.MapToInternal(configuration));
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
        return ConfigurationMapper.MapToDto(_networkOptions.Value);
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
        Replace(_networkOptions, ConfigurationMapper.MapToInternal(configuration));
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
        return ConfigurationMapper.MapToDto(_metadataOptions.Value);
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
        Replace(_metadataOptions, ConfigurationMapper.MapToInternal(configuration));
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
        return ConfigurationMapper.MapToDto(_xbmcMetadataOptions.Value);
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
        Replace(_xbmcMetadataOptions, ConfigurationMapper.MapToInternal(configuration));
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
        return ConfigurationMapper.MapToDto(_liveTvOptions.Value);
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
        Replace(_liveTvOptions, ConfigurationMapper.MapToInternal(configuration));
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
        var brandingOptions = _brandingOptions.Value;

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
        _brandingOptions.Update(c =>
        {
            // Preserve SplashscreenLocation; only update the properties exposed by BrandingOptionsDto.
            c.LoginDisclaimer = configuration.LoginDisclaimer;
            c.CustomCss = configuration.CustomCss;
            c.SplashscreenEnabled = configuration.SplashscreenEnabled;
        });

        return NoContent();
    }

    private static void Replace<T>(IWritableOptions<T> options, T replacement)
        where T : class, new()
    {
        options.Update(current =>
        {
            foreach (var property in typeof(T).GetProperties())
            {
                if (property.CanWrite)
                {
                    property.SetValue(current, property.GetValue(replacement));
                }
            }
        });
    }
}
