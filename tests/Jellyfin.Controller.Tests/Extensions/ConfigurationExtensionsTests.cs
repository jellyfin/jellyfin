using System.Collections.Generic;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Configuration;
using Xunit;
using static MediaBrowser.Controller.Extensions.ConfigurationExtensions;

namespace Jellyfin.Controller.Tests.Extensions;

public class ConfigurationExtensionsTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    [InlineData("true", false, true)]
    [InlineData("True", false, true)]
    [InlineData("false", true, false)]
    [InlineData("False", true, false)]
    [InlineData("true", true, true)]
    [InlineData("false", false, false)]
    public void IsMetricsEnabled_OverrideTakesPrecedence(string? overrideValue, bool fileValue, bool expected)
    {
        var startupConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { EnableMetricsKey, overrideValue }
            })
            .Build();
        var serverConfig = new ServerConfiguration { EnableMetrics = fileValue };

        Assert.Equal(expected, startupConfig.IsMetricsEnabled(serverConfig));
    }

    [Fact]
    public void IsMetricsEnabled_KeyIsCaseInsensitive()
    {
        var startupConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "ENABLEMETRICS", "true" }
            })
            .Build();

        Assert.True(startupConfig.IsMetricsEnabled(new ServerConfiguration()));
    }
}
