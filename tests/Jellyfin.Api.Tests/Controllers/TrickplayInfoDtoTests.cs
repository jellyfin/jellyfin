using System.Linq;
using System.Text.Json;
using Jellyfin.Extensions.Json;
using MediaBrowser.Model.Dto;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

public sealed class TrickplayInfoDtoTests
{
    [Fact]
    public void DeserializesFromItemJson()
    {
        // Regression test for https://github.com/jellyfin/jellyfin/issues/19010
        // The only constructor took a TrickplayInfo, which no property bound to, so
        // System.Text.Json could not build the DTO when an item carried trickplay.
        const string Json = "{\"Trickplay\":{\"media-1\":{\"320\":{\"Width\":320,\"Height\":180,\"TileWidth\":10,\"TileHeight\":10,\"ThumbnailCount\":100,\"Interval\":10000,\"Bandwidth\":1234}}}}";

        var dto = JsonSerializer.Deserialize<BaseItemDto>(Json, JsonDefaults.Options);

        Assert.NotNull(dto);
        Assert.NotNull(dto.Trickplay);
        var info = Assert.Single(dto.Trickplay.Values.SelectMany(v => v.Values));
        Assert.Equal(320, info.Width);
        Assert.Equal(180, info.Height);
        Assert.Equal(10, info.TileWidth);
        Assert.Equal(10, info.TileHeight);
        Assert.Equal(100, info.ThumbnailCount);
        Assert.Equal(10000, info.Interval);
        Assert.Equal(1234, info.Bandwidth);
    }
}
