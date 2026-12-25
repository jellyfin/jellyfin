using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using Jellyfin.Server.Extensions;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

public sealed class ConfigurationControllerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private static string? _accessToken;

    public ConfigurationControllerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetConfiguration_Unauthorized_Unauthorized()
    {
        var client = _factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, GetUrl("encoding"));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UpdateConfiguration_CamelCaseProperties_AreApplied()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        await PostConfiguration(client, "encoding", """{"h264Crf":18,"enableHardwareEncoding":false}""");

        using var request = new HttpRequestMessage(HttpMethod.Get, GetUrl("encoding"));
        request.Headers.Accept.ParseAdd(JsonDefaults.CamelCaseMediaType);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(body);
        Assert.NotNull(body["h264Crf"]);
        Assert.Equal(18, body["h264Crf"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("encoding", "null")]
    [InlineData("encoding", """{"H264Crf":null}""")]
    [InlineData("network", """{"InternalHttpPort":"invalid"}""")]
    [InlineData("network", """{"BaseUrl":null}""")]
    [InlineData("network", """{"LocalNetworkSubnets":null}""")]
    [InlineData("network", """{"LocalNetworkAddresses":null}""")]
    [InlineData("network", """{"KnownProxies":null}""")]
    [InlineData("network", """{"VirtualInterfaceNames":null}""")]
    [InlineData("network", """{"PublishedServerUriBySubnet":null}""")]
    [InlineData("network", """{"RemoteIPFilter":null}""")]
    [InlineData("livetv", """{"TunerHosts":null}""")]
    [InlineData("livetv", """{"ListingProviders":null}""")]
    [InlineData("livetv", """{"MediaLocationsCreated":null}""")]
    [InlineData("livetv", """{"RecordingPostProcessorArguments":null}""")]
    [InlineData("xbmcmetadata", """{"ReleaseDateFormat":null}""")]
    [InlineData("", """{"ServerName":null}""")]
    public async Task UpdateConfiguration_InvalidRequest_DoesNotSave(string key, string json)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        using var content = new StringContent(json, Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl(key), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(nameof(ServerConfiguration.CachePath))]
    [InlineData(nameof(ServerConfiguration.MetadataPath))]
    public async Task UpdateConfiguration_NewPath_IsUsedImmediately(string property)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var newPath = Directory.CreateDirectory(Path.Combine(paths.ProgramDataPath, "new-" + property)).FullName;

        var configuration = await GetServerConfiguration(client);
        configuration[property] = newPath;
        await PostConfiguration(client, string.Empty, configuration.ToJsonString());

        Assert.Equal(newPath, property == nameof(ServerConfiguration.CachePath) ? paths.CachePath : paths.InternalMetadataPath);
    }

    [Theory]
    [InlineData(nameof(ServerConfiguration.CachePath))]
    [InlineData(nameof(ServerConfiguration.MetadataPath))]
    public async Task UpdateConfiguration_MissingPath_IsRejected(string property)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var missingPath = Path.Combine(paths.ProgramDataPath, "missing-" + property);

        var configuration = await GetServerConfiguration(client);
        configuration[property] = missingPath;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl(string.Empty), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual(missingPath, (string?)(await GetServerConfiguration(client))[property]);
    }

    [Fact]
    public async Task UpdateConfiguration_NewEncoderAppPath_IsRejected()
    {
        const string NewPath = "/some/other/program";
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

        // The server starts this program, so an admin account must not be enough to replace it.
        var configuration = JsonNode.Parse(await client.GetStringAsync(GetUrl("encoding"), TestContext.Current.CancellationToken))!;
        configuration[nameof(EncodingOptions.EncoderAppPath)] = NewPath;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl("encoding"), content, TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccessStatusCode, $"The new path was accepted with status {(int)response.StatusCode}.");
        var saved = JsonNode.Parse(await client.GetStringAsync(GetUrl("encoding"), TestContext.Current.CancellationToken))!;
        Assert.NotEqual(NewPath, (string?)saved[nameof(EncodingOptions.EncoderAppPath)]);
    }

    [Fact]
    public async Task UpdateConfiguration_MissingTranscodingPath_IsRejected()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var missingPath = Path.Combine(paths.ProgramDataPath, "missing-transcodes");

        var configuration = JsonNode.Parse(await client.GetStringAsync(GetUrl("encoding"), TestContext.Current.CancellationToken))!;
        configuration[nameof(EncodingOptions.TranscodingTempPath)] = missingPath;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl("encoding"), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var saved = JsonNode.Parse(await client.GetStringAsync(GetUrl("encoding"), TestContext.Current.CancellationToken))!;
        Assert.NotEqual(missingPath, (string?)saved[nameof(EncodingOptions.TranscodingTempPath)]);
    }

    [Theory]
    [InlineData(nameof(LiveTvOptions.RecordingPath))]
    [InlineData(nameof(LiveTvOptions.MovieRecordingPath))]
    [InlineData(nameof(LiveTvOptions.SeriesRecordingPath))]
    public async Task UpdateConfiguration_MissingRecordingPath_IsRejected(string property)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var missingPath = Path.Combine(paths.ProgramDataPath, "missing-" + property);

        var configuration = JsonNode.Parse(await client.GetStringAsync(GetUrl("livetv"), TestContext.Current.CancellationToken))!;
        configuration[property] = missingPath;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl("livetv"), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var saved = JsonNode.Parse(await client.GetStringAsync(GetUrl("livetv"), TestContext.Current.CancellationToken))!;
        Assert.NotEqual(missingPath, (string?)saved[property]);
    }

    [Fact]
    public async Task UpdateConfiguration_MissingCertificate_IsRejected()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var paths = _factory.Services.GetRequiredService<IServerApplicationPaths>();
        var missingPath = Path.Combine(paths.ProgramDataPath, "missing.pfx");

        var configuration = JsonNode.Parse(await client.GetStringAsync(GetUrl("network"), TestContext.Current.CancellationToken))!;
        configuration[nameof(NetworkConfiguration.CertificatePath)] = missingPath;
        using var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl("network"), content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var saved = JsonNode.Parse(await client.GetStringAsync(GetUrl("network"), TestContext.Current.CancellationToken))!;
        Assert.NotEqual(missingPath, (string?)saved[nameof(NetworkConfiguration.CertificatePath)]);
    }

    [Fact]
    public async Task UpdateConfiguration_UnknownUICulture_IsSaved()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        var configuration = await GetServerConfiguration(client);
        var original = configuration.ToJsonString();

        try
        {
            // Which names are unknown depends on the platform, but this one is not valid anywhere.
            configuration[nameof(ServerConfiguration.UICulture)] = "not a culture";

            await PostConfiguration(client, string.Empty, configuration.ToJsonString());
        }
        finally
        {
            await PostConfiguration(client, string.Empty, original);
        }
    }

    private static string GetUrl(string key)
    {
        return string.IsNullOrEmpty(key) ? "/System/Configuration" : "/System/Configuration/" + key;
    }

    private static async Task<JsonNode> GetServerConfiguration(HttpClient client)
        => JsonNode.Parse(await client.GetStringAsync(GetUrl(string.Empty), TestContext.Current.CancellationToken))!;

    private async Task PostConfiguration(HttpClient client, string key, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, MediaTypeNames.Application.Json);
        using var response = await client.PostAsync(GetUrl(key), content, TestContext.Current.CancellationToken);
        Assert.True(
            response.StatusCode == HttpStatusCode.NoContent,
            $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
    }
}
