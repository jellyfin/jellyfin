using System;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Scanner.Benchmarks.Plugin;

/// <summary>
/// Makes the server load this assembly.
/// </summary>
/// <param name="applicationPaths">The application paths.</param>
/// <param name="xmlSerializer">The XML serializer.</param>
public class BenchmarkPlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
    : BasePlugin<BasePluginConfiguration>(applicationPaths, xmlSerializer)
{
    /// <inheritdoc />
    public override string Name => "Scanner Benchmark";

    /// <inheritdoc />
    public override Guid Id => new("5d0c1c52-5b1f-4a43-9c0e-6a2f3d1b7e10");
}
