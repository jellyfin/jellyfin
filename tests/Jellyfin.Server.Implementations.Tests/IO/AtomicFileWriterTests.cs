using System;
using System.IO;
using System.Text;
using Emby.Server.Implementations.IO;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.IO;

public sealed class AtomicFileWriterTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("jellyfin-atomic-writer-test-");

    public void Dispose() => _directory.Delete(recursive: true);

    private static void WriteContent(Stream stream) => stream.Write(Encoding.UTF8.GetBytes("replacement"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_Normal_ReplacesFile(bool exists)
    {
        var path = Path.Combine(_directory.FullName, "config.xml");
        if (exists)
        {
            File.WriteAllText(path, "old");
        }

        AtomicFileWriter.Write(path, WriteContent);
        Assert.Equal("replacement", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Write_Busy_CopiesOnLinuxOnly()
    {
        var path = Path.Combine(_directory.FullName, "config.xml");
        File.WriteAllText(path, "old");
        var error = new IOException("busy", 16);
        if (OperatingSystem.IsLinux())
        {
            AtomicFileWriter.Write(path, WriteContent, (_, _) => throw error);
            Assert.Equal("replacement", File.ReadAllText(path));
        }
        else
        {
            Assert.Same(error, Assert.Throws<IOException>(() => AtomicFileWriter.Write(path, WriteContent, (_, _) => throw error, (src, dst) => File.Copy(src, dst, true))));
            Assert.Equal("old", File.ReadAllText(path));
        }

        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Write_Busy_CopyFailsAfterPartialWrite_PreservesBothExceptions()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Path.Combine(_directory.FullName, "config.xml");
        File.WriteAllText(path, "old");
        var moveError = new IOException("busy", 16);
        var copyError = new IOException("partial copy");
        var error = Assert.Throws<AggregateException>(() => AtomicFileWriter.Write(path, WriteContent, (_, _) => throw moveError, (_, dst) =>
        {
            File.WriteAllText(dst, "partial");
            throw copyError;
        }));
        Assert.Same(moveError, error.InnerExceptions[0]);
        Assert.Same(copyError, error.InnerExceptions[1]);
        Assert.Equal("partial", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Write_OtherError_DoesNotCopy()
    {
        var path = Path.Combine(_directory.FullName, "config.xml");
        File.WriteAllText(path, "old");
        var moveError = new IOException("other", 5);
        var copied = false;
        Assert.Same(moveError, Assert.Throws<IOException>(() => AtomicFileWriter.Write(path, WriteContent, (_, _) => throw moveError, (_, _) => copied = true)));
        Assert.False(copied);
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void Write_Busy_TruncatesOldContent()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Path.Combine(_directory.FullName, "config.xml");
        File.WriteAllText(path, "old content that is much longer than replacement");
        AtomicFileWriter.Write(path, WriteContent, (_, _) => throw new IOException("busy", 16));
        Assert.Equal("replacement", File.ReadAllText(path));
    }

    [Fact]
    public void Write_Busy_SwappedSymlinkIsFollowed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Path.Combine(_directory.FullName, "config.xml");
        var target = Path.Combine(_directory.FullName, "target.xml");
        File.WriteAllText(path, "old");
        File.WriteAllText(target, "untouched");
        AtomicFileWriter.Write(path, WriteContent, (_, _) =>
        {
            File.Delete(path);
            File.CreateSymbolicLink(path, target);
            throw new IOException("busy", 16);
        });
        Assert.Equal("replacement", File.ReadAllText(target));
    }

    [Fact]
    public void Write_Busy_SymlinkIsFollowed()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var target = Path.Combine(_directory.FullName, "target.xml");
        var link = Path.Combine(_directory.FullName, "link.xml");
        File.WriteAllText(target, "old");
        File.CreateSymbolicLink(link, target);
        AtomicFileWriter.Write(link, WriteContent, (_, _) => throw new IOException("busy", 16));
        Assert.Equal("replacement", File.ReadAllText(target));
        Assert.NotNull(File.ResolveLinkTarget(link, false));
        Assert.Equal(2, _directory.GetFiles().Length);
    }
}
