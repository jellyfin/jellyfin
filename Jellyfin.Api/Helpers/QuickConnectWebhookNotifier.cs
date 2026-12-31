using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.QuickConnect;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// Sends optional webhook notifications when a Quick Connect request is initiated.
/// </summary>
public class QuickConnectWebhookNotifier
{
    internal const string WebhookUrlEnvVar = "JELLYFIN_QUICKCONNECT_WEBHOOK_URL";
    internal const string WebhookFormatEnvVar = "JELLYFIN_QUICKCONNECT_WEBHOOK_FORMAT";
    internal const string WebhookTokenEnvVar = "JELLYFIN_QUICKCONNECT_WEBHOOK_TOKEN";
    internal const string PublicUrlEnvVar = "JELLYFIN_QUICKCONNECT_PUBLIC_URL";

    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(5);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServerConfigurationManager _serverConfigurationManager;
    private readonly ILogger<QuickConnectWebhookNotifier> _logger;
    private readonly Func<string, string?> _environmentVariableProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="QuickConnectWebhookNotifier"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="serverConfigurationManager">The server configuration manager.</param>
    /// <param name="logger">The logger.</param>
    public QuickConnectWebhookNotifier(
        IHttpClientFactory httpClientFactory,
        IServerConfigurationManager serverConfigurationManager,
        ILogger<QuickConnectWebhookNotifier> logger)
        : this(httpClientFactory, serverConfigurationManager, logger, Environment.GetEnvironmentVariable)
    {
    }

    internal QuickConnectWebhookNotifier(
        IHttpClientFactory httpClientFactory,
        IServerConfigurationManager serverConfigurationManager,
        ILogger<QuickConnectWebhookNotifier> logger,
        Func<string, string?> environmentVariableProvider)
    {
        _httpClientFactory = httpClientFactory;
        _serverConfigurationManager = serverConfigurationManager;
        _logger = logger;
        _environmentVariableProvider = environmentVariableProvider;
    }

    /// <summary>
    /// Fires a non-blocking webhook notification for a newly initiated Quick Connect request when configured.
    /// </summary>
    /// <param name="result">The initiated Quick Connect request.</param>
    /// <param name="requestBaseUrl">The base URL observed from the incoming HTTP request, if available.</param>
    public void NotifyInitiated(QuickConnectResult result, string? requestBaseUrl)
    {
        var rawWebhookUrl = _environmentVariableProvider(WebhookUrlEnvVar);
        if (string.IsNullOrWhiteSpace(rawWebhookUrl))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(_requestTimeout);
            await SendAsync(result, requestBaseUrl, cts.Token).ConfigureAwait(false);
        });
    }

    internal HttpRequestMessage? BuildRequest(QuickConnectResult result, string? requestBaseUrl)
    {
        var rawWebhookUrl = _environmentVariableProvider(WebhookUrlEnvVar);
        if (string.IsNullOrWhiteSpace(rawWebhookUrl))
        {
            return null;
        }

        if (!TryParseHttpUri(rawWebhookUrl.Trim(), out var webhookUri))
        {
            _logger.LogWarning("Ignoring invalid {EnvVar} value; expected an HTTP or HTTPS URI", WebhookUrlEnvVar);
            return null;
        }

        var format = ResolveFormat(webhookUri);
        var serverName = _serverConfigurationManager.Configuration.ServerName;
        if (string.IsNullOrWhiteSpace(serverName))
        {
            serverName = "Jellyfin";
        }

        var formattedCode = FormatCode(result.Code);
        var approveUrl = BuildApproveUrl(result.Code, requestBaseUrl);

        var request = new HttpRequestMessage(HttpMethod.Post, webhookUri);
        var token = _environmentVariableProvider(WebhookTokenEnvVar);
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        }

        if (string.Equals(format, "ntfy", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.TryAddWithoutValidation("Title", $"{serverName} Quick Connect");
            request.Headers.TryAddWithoutValidation("Tags", "tv,key");
            request.Headers.TryAddWithoutValidation("Priority", "high");
            if (!string.IsNullOrEmpty(approveUrl))
            {
                request.Headers.TryAddWithoutValidation("Click", approveUrl);
                request.Headers.TryAddWithoutValidation("Actions", $"view, Approve, {approveUrl}, clear=true");
            }

            var message = $"{result.AppName} on {result.DeviceName} wants to sign in (Code: {formattedCode})";
            request.Content = new StringContent(message, Encoding.UTF8, MediaTypeNames.Text.Plain);
            return request;
        }

        var payload = new
        {
            @event = "quick_connect.initiated",
            serverName,
            code = result.Code,
            deviceName = result.DeviceName,
            appName = result.AppName,
            appVersion = result.AppVersion,
            approveUrl,
            dateAdded = result.DateAdded.ToString("O", CultureInfo.InvariantCulture)
        };

        var json = JsonSerializer.Serialize(payload);
        request.Content = new StringContent(json, Encoding.UTF8, MediaTypeNames.Application.Json);
        return request;
    }

    internal async Task SendAsync(QuickConnectResult result, string? requestBaseUrl, CancellationToken cancellationToken)
    {
        using var request = BuildRequest(result, requestBaseUrl);
        if (request is null)
        {
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient(NamedClient.Default);
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Quick Connect webhook returned status code {StatusCode}",
                    (int)response.StatusCode);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Quick Connect webhook timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Quick Connect webhook delivery failed");
        }
    }

    private string ResolveFormat(Uri webhookUri)
    {
        var configuredFormat = _environmentVariableProvider(WebhookFormatEnvVar);
        if (!string.IsNullOrWhiteSpace(configuredFormat))
        {
            return configuredFormat.Trim();
        }

        return webhookUri.Host.Contains("ntfy", StringComparison.OrdinalIgnoreCase)
            ? "ntfy"
            : "json";
    }

    private string? BuildApproveUrl(string code, string? requestBaseUrl)
    {
        var configuredPublicUrl = _environmentVariableProvider(PublicUrlEnvVar);
        var candidateBase = !string.IsNullOrWhiteSpace(configuredPublicUrl)
            ? configuredPublicUrl.Trim()
            : requestBaseUrl?.Trim();

        if (string.IsNullOrWhiteSpace(candidateBase) || !TryParseHttpUri(candidateBase, out var baseUri))
        {
            return null;
        }

        var normalizedBase = baseUri.GetLeftPart(UriPartial.Authority)
            + baseUri.AbsolutePath.TrimEnd('/');
        return $"{normalizedBase}/quickconnect?code={Uri.EscapeDataString(code)}";
    }

    private static string FormatCode(string code)
    {
        var trimmed = code.Trim();
        if (trimmed.Length == 6)
        {
            return $"{trimmed[..3]} {trimmed[3..]}";
        }

        return trimmed;
    }

    private static bool TryParseHttpUri(string value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            && (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }
}
