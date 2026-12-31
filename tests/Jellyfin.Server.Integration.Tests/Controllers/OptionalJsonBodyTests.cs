using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Controllers;

/// <summary>
/// Tests that endpoints accepting IDs in an optional JSON body keep behaving as before for query-only clients.
/// </summary>
public sealed class OptionalJsonBodyTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;
    private static string? _accessToken;

    public OptionalJsonBodyTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    private async Task<HttpClient> CreateAuthorizedClientAsync()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));
        return client;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? body, string? mediaType)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = mediaType is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("x", "text/plain")]
    [InlineData("a=b", "application/x-www-form-urlencoded")]
    [InlineData("x", "application/octet-stream")]
    [InlineData("x", null)]
    [InlineData("[]", "application/json")]
    [InlineData("{", "application/json")]
    [InlineData("{\"Ids\":null}", "application/json")]
    [InlineData("{\"Ids\":[]}", "application/json")]
    public async Task DeleteItems_QueryIdsWithIgnoredBody_UsesQuery(string body, string? mediaType)
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Delete, $"Items?ids={Guid.NewGuid()}", body, mediaType);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteItems_NullIdsInBody_NoContent()
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Delete, "Items", "{\"Ids\":null}", "application/json");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task DeleteItems_MalformedJsonBodyWithoutQuery_BadRequest()
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Delete, "Items", "{", "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("Sessions/{0}/Playing?itemIds={0}", null)]
    [InlineData("Sessions/{0}/Playing?itemIds={0}&playCommand=Foo", null)]
    [InlineData("Sessions/{0}/Playing?itemIds={0}&playCommand=99", null)]
    [InlineData("Sessions/{0}/Playing?itemIds={0}&playCommand=Foo", "{\"PlayCommand\":\"PlayNow\"}")]
    [InlineData("Sessions/{0}/Playing", "{\"PlayCommand\":99}")]
    [InlineData("Sessions/{0}/Playing", "{}")]
    public async Task Play_MissingOrInvalidPlayCommand_ValidationProblem(string format, string? body)
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Post, string.Format(System.Globalization.CultureInfo.InvariantCulture, format, Guid.NewGuid()), body, body is null ? null : "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("playCommand", out _));
    }

    [Theory]
    [InlineData("Sessions/{0}/Playing?itemIds={0}&playCommand=PlayNow", null)]
    [InlineData("Sessions/{0}/Playing", "{\"PlayCommand\":\"PlayNow\",\"ItemIds\":[\"{0}\"]}")]
    public async Task Play_ValidPlayCommand_ReachesSessionLookup(string format, string? body)
    {
        var client = await CreateAuthorizedClientAsync();
        var id = Guid.NewGuid().ToString();

        using var response = await SendAsync(client, HttpMethod.Post, format.Replace("{0}", id, StringComparison.Ordinal), body?.Replace("{0}", id, StringComparison.Ordinal), body is null ? null : "application/json");

        // The session doesn't exist, so a 404 shows the request passed validation.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("x", "text/plain")]
    [InlineData("a=b", "application/x-www-form-urlencoded")]
    [InlineData("x", null)]
    [InlineData("{", "application/json")]
    public async Task CreatePlaylist_QueryNameWithIgnoredBody_Ok(string body, string? mediaType)
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Post, "Playlists?name=QueryPlaylist", body, mediaType);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreatePlaylist_JsonBody_Ok()
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Post, "Playlists", "{\"Name\":\"BodyPlaylist\"}", "application/json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreatePlaylist_JsonBodyWithoutName_BadRequest()
    {
        var client = await CreateAuthorizedClientAsync();

        using var response = await SendAsync(client, HttpMethod.Post, "Playlists", "{}", "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
