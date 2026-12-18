using System.Collections.Generic;
using Emby.Server.Implementations;
using MediaBrowser.Controller.Extensions;
using Microsoft.Extensions.Configuration;
using Xunit;
using static MediaBrowser.Controller.Extensions.ConfigurationExtensions;

namespace Jellyfin.Server.Tests
{
    public class StartupOptionsTests
    {
        [Fact]
        public void ConvertToConfig_NoStorageCheckSet_AddsSkipStorageCheck()
        {
            var config = new StartupOptions { NoStorageCheck = true }.ConvertToConfig();

            Assert.True(config.TryGetValue(SkipStorageCheckKey, out var value));
            Assert.Equal(bool.TrueString, value);
        }

        [Fact]
        public void ConvertToConfig_Default_DoesNotAddSkipStorageCheck()
        {
            var config = new StartupOptions().ConvertToConfig();

            Assert.False(config.ContainsKey(SkipStorageCheckKey));
        }

        [Fact]
        public void DefaultConfiguration_SkipStorageCheck_IsFalse()
        {
            Assert.Equal(bool.FalseString, ConfigurationOptions.DefaultConfiguration[SkipStorageCheckKey]);
        }

        [Fact]
        public void GetSkipStorageCheck_KeySetToTrue_ReturnsTrue()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { { "SkipStorageCheck", "true" } })
                .Build();

            Assert.True(configuration.GetSkipStorageCheck());
        }

        [Fact]
        public void GetSkipStorageCheck_KeyMissing_ReturnsFalse()
        {
            var configuration = new ConfigurationBuilder().Build();

            Assert.False(configuration.GetSkipStorageCheck());
        }
    }
}
