using System.Text.Json;
using MediaBrowser.Model.Dto;
using Xunit;

namespace Jellyfin.Api.Tests.Dto;

public sealed class TrickplayInfoDtoTests
{
    [Fact]
    public void Deserialize_BaseItemDtoWithTrickplay_RoundTrips()
    {
        // Regression test for https://github.com/jellyfin/jellyfin/issues/19010
        // A BaseItemDto returned by GET must be accepted back by POST /Items/{itemId}
        // when it contains trickplay information.
        const string json = """
            {
              "Name": "Movie",
              "Trickplay": {
                "media-source-id": {
                  "320": {
                    "Width": 320,
                    "Height": 180,
                    "TileWidth": 10,
                    "TileHeight": 10,
                    "ThumbnailCount": 100,
                    "Interval": 10000,
                    "Bandwidth": 123456
                  }
                }
              }
            }
            """;

        var item = JsonSerializer.Deserialize<BaseItemDto>(json);

        Assert.NotNull(item);
        var trickplay = item.Trickplay["media-source-id"][320];
        Assert.Equal(320, trickplay.Width);
        Assert.Equal(180, trickplay.Height);
        Assert.Equal(10, trickplay.TileWidth);
        Assert.Equal(10, trickplay.TileHeight);
