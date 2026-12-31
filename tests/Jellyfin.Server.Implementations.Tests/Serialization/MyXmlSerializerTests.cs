using System;
using System.Collections.Generic;
using System.IO;
using Emby.Server.Implementations.Serialization;
using MediaBrowser.Model.Configuration;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Serialization;

public sealed class MyXmlSerializerTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("jellyfin-serializer-test-");

    [Fact]
    public void SerializeToFile_Success_OverwritesExistingFile()
    {
        var path = Path.Combine(_directory.FullName, "system.xml");
        File.WriteAllText(path, "old content");

        new MyXmlSerializer().SerializeToFile(new ServerConfiguration { IsStartupWizardCompleted = true }, path);

        Assert.Contains("<IsStartupWizardCompleted>true</IsStartupWizardCompleted>", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void SerializeToFile_Success_CreatesMissingFile()
    {
        var path = Path.Combine(_directory.FullName, "system.xml");

        new MyXmlSerializer().SerializeToFile(new ServerConfiguration { IsStartupWizardCompleted = true }, path);

        Assert.Contains("<IsStartupWizardCompleted>true</IsStartupWizardCompleted>", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void SerializeToFile_Failure_LeavesExistingFileIntact()
    {
        var path = Path.Combine(_directory.FullName, "system.xml");
        File.WriteAllText(path, "old content");

        // XmlSerializer cannot serialize dictionaries and throws.
        Assert.Throws<NotSupportedException>(
            () => new MyXmlSerializer().SerializeToFile(new Dictionary<string, string>(), path));

        Assert.Equal("old content", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void SerializeToFile_Success_PreservesUnixFileMode()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(_directory.FullName, "system.xml");
        File.WriteAllText(path, "old content");
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(path, mode);

        new MyXmlSerializer().SerializeToFile(new ServerConfiguration(), path);

        Assert.Equal(mode, File.GetUnixFileMode(path));
    }

    [Fact]
    public void SerializeToFile_Success_PreservesSymlink()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var targetPath = Path.Combine(_directory.FullName, "real-system.xml");
        var linkPath = Path.Combine(_directory.FullName, "system.xml");
        File.WriteAllText(targetPath, "old content");
        File.CreateSymbolicLink(linkPath, targetPath);

        new MyXmlSerializer().SerializeToFile(new ServerConfiguration { IsStartupWizardCompleted = true }, linkPath);

        Assert.NotNull(File.ResolveLinkTarget(linkPath, returnFinalTarget: true));
        Assert.Contains("<IsStartupWizardCompleted>true</IsStartupWizardCompleted>", File.ReadAllText(targetPath), StringComparison.Ordinal);
        Assert.Equal(2, _directory.GetFiles().Length);
    }

    public void Dispose()
    {
        _directory.Delete(true);
    }
}
