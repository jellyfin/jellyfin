using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Scanner.Tests.PluginCompat;

/// <summary>
/// Answers the requests of online providers. Nothing reaches the network. Every image exists, on any host whose name starts with "image".
/// </summary>
internal sealed class StubWebServer : HttpMessageHandler
{
    private readonly List<(string Address, string QueryPart, string Json)> _responses = [];

    /// <summary>
    /// Gets the addresses that were requested, except for images.
    /// </summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>
    /// Gets the requests that no response was added for.
    /// </summary>
    public ConcurrentQueue<string> UnexpectedRequests { get; } = new();

    /// <summary>
    /// Adds a response.
    /// </summary>
    /// <param name="address">The host and path.</param>
    /// <param name="json">The response.</param>
    /// <param name="queryPart">What the query has to contain. The response that was added first wins.</param>
    public void Add(string address, string json, string queryPart = "") => _responses.Add((address, queryPart, json));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var address = (uri.Host + uri.AbsolutePath).TrimEnd('/');
        if (address.StartsWith("image", StringComparison.Ordinal))
        {
            // The content tells where an image came from.
            var image = new StringContent(uri.AbsoluteUri);
            image.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(new HttpResponseMessage { RequestMessage = request, Content = image });
        }

        var query = WebUtility.UrlDecode(uri.Query);
        Requests.Enqueue(address);

        var index = _responses.FindIndex(r => r.Address == address && query.Contains(r.QueryPart, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            UnexpectedRequests.Enqueue(uri.AbsoluteUri);
        }

        return Task.FromResult(new HttpResponseMessage(index < 0 ? HttpStatusCode.NotFound : HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent(index < 0 ? "{}" : _responses[index].Json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        });
    }
}
