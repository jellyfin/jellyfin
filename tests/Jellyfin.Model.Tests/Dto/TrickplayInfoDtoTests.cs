using System.Text.Json;
using MediaBrowser.Model.Dto;
using Xunit;

namespace Jellyfin.Model.Tests.Dto
{
    public class TrickplayInfoDtoTests
    {
        [Fact]
        public void Deserialize_Json_Success()
        {
            const string json = "{\"Width\":320,\"Height\":180,\"TileWidth\":10,\"TileHeight\":10,\"ThumbnailCount\":100,\"Interval\":10000,\"Bandwidth\":123456}";

            var dto = JsonSerializer.Deserialize<TrickplayInfoDto>(json);

            Assert.NotNull(dto);
            Assert.Equal(320, dto!.Width);
            Assert.Equal(180, dto.Height);
            Assert.Equal(10, dto.TileWidth);
            Assert.Equal(10, dto.TileHeight);
            Assert.Equal(100, dto.ThumbnailCount);
            Assert.Equal(10000, dto.Interval);
            Assert.Equal(123456, dto.Bandwidth);
        }

        [Fact]
        public void Serialize_RoundTrip_Success()
        {
            var original = JsonSerializer.Deserialize<TrickplayInfoDto>(
                "{\"Width\":640,\"Height\":360,\"TileWidth\":5,\"TileHeight\":5,\"ThumbnailCount\":42,\"Interval\":5000,\"Bandwidth\":99999}");

            var json = JsonSerializer.Serialize(original);
            var roundTripped = JsonSerializer.Deserialize<TrickplayInfoDto>(json);

            Assert.NotNull(roundTripped);
            Assert.Equal(original, roundTripped);
        }
    }
}
