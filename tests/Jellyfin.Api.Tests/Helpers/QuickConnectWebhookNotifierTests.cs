using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.QuickConnect;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public class QuickConnectWebhookNotifierTests
{
    private static readonly QuickConnectResult _sampleResult = new(
        secret: "super-secret-value",
        code: "482910",
        dateAdded: new DateTime(2026, 12, 7, 1, 2, 3, DateTimeKind.Utc),
        deviceId: "device-id-123",
        deviceName: "Apple TV",
        appName: "Swiftfin",
        appVersion: "1.3.0");

    private static QuickConnectWebhookNotifier CreateNotifier(
        IReadOnlyDictionary<string, string?> env,
        HttpMessageHandler? handler = null,
        string serverName = "MediaServer")
    {
        var configManager = new Mock<IServerConfigurationManager>();
        configManager.Setup(x => x.Configuration).Returns(new ServerConfiguration
        {
            ServerName = serverName
        });

        var factory = new Mock<IHttpClientFactory>();
        factory
            .Setup(x => x.CreateClient(NamedClient.Default))
            .Returns(() => new HttpClient(handler ?? new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));

        return new QuickConnectWebhookNotifier(
            factory.Object,
            configManager.Object,
            NullLogger<QuickConnectWebhookNotifier>.Instance,
            key => env.TryGetValue(key, out var value) ? value : null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://example.com/hook")]
    [InlineData("not-a-uri")]
    public void BuildRequest_MissingOrInvalidWebhookUrl_ReturnsNull(string? webhookUrl)
    {
        var env = new Dictionary<string, string?>
        {
            [QuickConnectWebhookNotifier.WebhookUrlEnvVar] = webhookUrl
        };

        var notifier = CreateNotifier(env);
        using var request = notifier.BuildRequest(_sampleResult, "http://localhost:8096");

        Assert.Null(request);
    }

    [Fact]
    public async Task BuildRequest_JsonFormat_SerializesExpectedPayloadWithoutSecretAndSetsBearerToken()
    {
        var env = new Dictionary<string, string?>
        {
            [QuickConnectWebhookNotifier.WebhookUrlEnvVar] = "https://hooks.example.com/quickconnect",
            [QuickConnectWebhookNotifier.WebhookTokenEnvVar] = "secret-bearer-token"
        };

        var notifier = CreateNotifier(env);
        using var request = notifier.BuildRequest(_sampleResult, "https://media.example.com:8096");

        Assert.NotNull(request);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://hooks.example.com/quickconnect"), request.RequestUri);
        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal("secret-bearer-token", request.Headers.Authorization?.Parameter);

        var body = await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        Assert.Equal("quick_connect.initiated", root.GetProperty("event").GetString());
        Assert.Equal("MediaServer", root.GetProperty("serverName").GetString());
        Assert.Equal("482910", root.GetProperty("code").GetString());
        Assert.Equal("Apple TV", root.GetProperty("deviceName").GetString());
        Assert.Equal("Swiftfin", root.GetProperty("appName").GetString());
        Assert.Equal("1.3.0", root.GetProperty("appVersion").GetString());
        Assert.Equal("https://media.example.com:8096/quickconnect?code=482910", root.GetProperty("approveUrl").GetString());
        Assert.False(root.TryGetProperty("secret", out _));
        Assert.DoesNotContain("super-secret-value", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildRequest_NtfyAutoDetectedAndHonorsPublicUrl_SetsHeadersAndBody()
    {
        var env = new Dictionary<string, string?>
        {
            [QuickConnectWebhookNotifier.WebhookUrlEnvVar] = "https://ntfy.example.com/jellyfin-alerts",
            [QuickConnectWebhookNotifier.PublicUrlEnvVar] = "https://tv.example.com/jellyfin/"
        };

        var notifier = CreateNotifier(env, serverName: "HomeTheater");
        using var request = notifier.BuildRequest(_sampleResult, "http://internal.local:8096");

        Assert.NotNull(request);
        Assert.Equal("HomeTheater Quick Connect", request.Headers.GetValues("Title").Single());
        Assert.Equal("tv,key", request.Headers.GetValues("Tags").Single());
        Assert.Equal("high", request.Headers.GetValues("Priority").Single());
        Assert.Equal("https://tv.example.com/jellyfin/quickconnect?code=482910", request.Headers.GetValues("Click").Single());
        Assert.Equal(
            "view, Approve, https://tv.example.com/jellyfin/quickconnect?code=482910, clear=true",
            request.Headers.GetValues("Actions").Single());

        var body = await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Swiftfin on Apple TV wants to sign in (Code: 482 910)", body);
    }

    [Fact]
    public async Task SendAsync_SwallowsHttpRequestException()
    {
        var env = new Dictionary<string, string?>
        {
            [QuickConnectWebhookNotifier.WebhookUrlEnvVar] = "https://hooks.example.com/quickconnect"
        };

        using var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Network unreachable"));
        var notifier = CreateNotifier(env, handler);

        var exception = await Record.ExceptionAsync(() =>
            notifier.SendAsync(_sampleResult, "https://media.example.com", TestContext.Current.CancellationToken));

        Assert.Null(exception);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_responder(request));
        }
    }
}
