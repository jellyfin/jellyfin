using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Branding;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests
{
    public sealed class BrandingControllerTests : IClassFixture<JellyfinApplicationFactory>
    {
        private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        private static string? _accessToken;

        private readonly JellyfinApplicationFactory _factory;

        public BrandingControllerTests(JellyfinApplicationFactory factory)
        {
            _factory = factory;
        }

        [Fact]
        public async Task GetConfiguration_ReturnsCorrectResponse()
        {
            // Arrange
            var client = _factory.CreateClient();

            // Act
            var response = await client.GetAsync("/Branding/Configuration", TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(MediaTypeNames.Application.Json, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Encoding.UTF8.BodyName, response.Content.Headers.ContentType?.CharSet);
            await response.Content.ReadFromJsonAsync<BrandingOptions>(TestContext.Current.CancellationToken);
        }

        [Theory]
        [InlineData("/Branding/Css")]
        [InlineData("/Branding/Css.css")]
        public async Task GetCss_ReturnsCorrectResponse(string url)
        {
            // Arrange
            var client = _factory.CreateClient();

            // Act
            var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.True(response.IsSuccessStatusCode);
            Assert.Equal("text/css", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Encoding.UTF8.BodyName, response.Content.Headers.ContentType?.CharSet);
        }

        [Fact]
        public async Task UploadCustomSplashscreen_Png_StoresTheDecodedImage()
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

            using var content = new StringContent(Convert.ToBase64String(_png));
            content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.Image.Png);
            using var response = await client.PostAsync("/Branding/Splashscreen", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            var location = _factory.Services.GetRequiredService<IServerConfigurationManager>()
                .GetConfiguration<BrandingOptions>("branding")
                .SplashscreenLocation;
            Assert.Equal("splashscreen-upload.png", Path.GetFileName(location));
            Assert.Equal(_png, await File.ReadAllBytesAsync(location!, TestContext.Current.CancellationToken));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(MediaTypeNames.Image.Jpeg)]
        public async Task UploadCustomSplashscreen_TypeMissingOrNotMatching_BadRequest(string? contentType)
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.AddAuthHeader(_accessToken ??= await AuthHelper.CompleteStartupAsync(client));

            using var content = new StringContent(Convert.ToBase64String(_png));
            content.Headers.ContentType = contentType is null ? null : new MediaTypeHeaderValue(contentType);
            using var response = await client.PostAsync("/Branding/Splashscreen", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }
}
