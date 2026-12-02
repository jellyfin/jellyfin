using MediaBrowser.Model.Session;
using Xunit;

namespace Jellyfin.Model.Tests.Session
{
    public class PlaybackStateSpeedTests
    {
        [Fact]
        public void PlaybackProgressInfo_DefaultSpeed_IsOne()
        {
            var info = new PlaybackProgressInfo();
            Assert.Equal(1.0, info.Speed);
        }

        [Fact]
        public void PlaybackStartInfo_DefaultSpeed_IsOne()
        {
            var info = new PlaybackStartInfo();
            Assert.Equal(1.0, info.Speed);
        }

        [Fact]
        public void PlayerStateInfo_DefaultSpeed_IsOne()
        {
            var info = new PlayerStateInfo();
            Assert.Equal(1.0, info.Speed);
        }
    }
}
