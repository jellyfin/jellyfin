using System;
using System.IO;
using Emby.Server.Implementations.AppBase;
using Emby.Server.Implementations.Serialization;
using MediaBrowser.Model.Configuration;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.AppBase;

public sealed class ConfigurationHelperTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("jellyfin-configuration-helper-test-");

    [Fact]
    public void GetXmlConfiguration_ChangedFile_ResavesAtomically()
    {
        var path = Path.Combine(_directory.FullName, "system.xml");
        File.WriteAllText(path, "<ServerConfiguration><IsStartupWizardCompleted>true</IsStartupWizardCompleted></ServerConfiguration>");

        var configuration = ConfigurationHelper.GetXmlConfiguration(typeof(ServerConfiguration), path, new MyXmlSerializer());

        Assert.True(Assert.IsType<ServerConfiguration>(configuration).IsStartupWizardCompleted);
        Assert.Contains("<IsStartupWizardCompleted>true</IsStartupWizardCompleted>", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void GetXmlConfiguration_MissingFile_CreatesIt()
    {
        var path = Path.Combine(_directory.FullName, "config", "system.xml");

        var configuration = ConfigurationHelper.GetXmlConfiguration(typeof(ServerConfiguration), path, new MyXmlSerializer());

        Assert.IsType<ServerConfiguration>(configuration);
        Assert.True(File.Exists(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    public void Dispose()
    {
        _directory.Delete(true);
    }
}
