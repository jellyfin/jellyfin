using Xunit;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// Keeps tests that use a <see cref="ServerHost"/> from running at the same time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ServerHostTests
{
    public const string Name = "Server host";
}
