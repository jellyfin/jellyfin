using System;
using System.IO;
using Jellyfin.Server.Implementations.StorageHelpers;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.StorageHelpers;

public sealed class StorageHelperTests : IDisposable
{
    private readonly string _testRoot;

    public StorageHelperTests()
    {
        _testRoot = Path.Combine(AppContext.BaseDirectory, "jellyfin-storage-helper-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    [Fact]
    public void TestDataDirectorySize_LinkInParentSegment_ErrorNamesResolvedPath()
    {
        var targetName = CreateLinkedDirectory();
        var path = Path.Combine(_testRoot, "link", "data");

        var exception = Assert.Throws<InvalidOperationException>(
            () => StorageHelper.TestDataDirectorySize(path, NullLogger.Instance, long.MaxValue));

        Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(targetName, "data"), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TestDataDirectorySize_NoLink_ErrorMessageUnchanged()
    {
        SkipIfTestRootIsBehindLink();
        var path = Path.Combine(_testRoot, "plain");

        var exception = Assert.Throws<InvalidOperationException>(
            () => StorageHelper.TestDataDirectorySize(path, NullLogger.Instance, long.MaxValue));

        Assert.StartsWith($"The path `{path}` has insufficient free space. Available: ", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("resolved to", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TestDataDirectorySize_NoLink_SuccessLogUnchanged()
    {
        SkipIfTestRootIsBehindLink();
        var path = Path.Combine(_testRoot, "plain");
        var logger = new Mock<ILogger>();

        StorageHelper.TestDataDirectorySize(path, logger.Object, 0);

        VerifyInformationLoggedOnce(logger);
        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) =>
                    v.ToString()!.StartsWith($"Storage path `{path}` (", StringComparison.Ordinal)
                    && !v.ToString()!.Contains("resolved to", StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public void TestDataDirectorySize_LinkInParentSegment_SuccessLogNamesResolvedPath()
    {
        var targetName = CreateLinkedDirectory();
        var path = Path.Combine(_testRoot, "link", "data");
        var logger = new Mock<ILogger>();

        StorageHelper.TestDataDirectorySize(path, logger.Object, 0);

        VerifyInformationLoggedOnce(logger);
        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) =>
                    v.ToString()!.Contains(path, StringComparison.Ordinal)
                    && v.ToString()!.Contains("resolved to", StringComparison.Ordinal)
                    && v.ToString()!.Contains(Path.Combine(targetName, "data"), StringComparison.Ordinal)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public void TestCommonPathsForStorageCapacity_SkipCheck_LogsOneWarningAndReadsNoPath()
    {
        var applicationPaths = new Mock<IApplicationPaths>(MockBehavior.Strict);
        var logger = new Mock<ILogger>();

        StorageHelper.TestCommonPathsForStorageCapacity(applicationPaths.Object, logger.Object, skipCheck: true);

        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    private static void VerifyInformationLoggedOnce(Mock<ILogger> logger)
    {
        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    private string CreateLinkedDirectory()
    {
        var targetName = "target-" + Guid.NewGuid().ToString("N");
        var target = Path.Combine(_testRoot, targetName);
        Directory.CreateDirectory(target);

        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_testRoot, "link"), target);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is UnauthorizedAccessException or IOException)
        {
            Assert.Skip("No privilege to create symbolic links: " + ex.Message);
        }

        return targetName;
    }

    private void SkipIfTestRootIsBehindLink()
    {
        Assert.SkipUnless(
            string.Equals(StorageHelper.GetFreeSpaceOf(_testRoot).ResolvedPath, _testRoot, StringComparison.Ordinal),
            "The test folder sits behind a directory link");
    }
}
