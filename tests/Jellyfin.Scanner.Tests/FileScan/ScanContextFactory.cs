using System;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Moq;

namespace Jellyfin.Scanner.Tests.FileScan;

internal static class ScanContextFactory
{
    public static ScanContext Create(
        IFileSystem fileSystem,
        string rootPath,
        CollectionType? collectionType = null,
        ScanMode mode = ScanMode.Incremental,
        string[]? libraryPaths = null)
    {
        var root = new LibraryScanRoot
        {
            LibraryId = Guid.NewGuid(),
            Path = rootPath,
            CollectionType = collectionType,
            LibraryOptions = new LibraryOptions
            {
                PathInfos = (libraryPaths ?? [rootPath]).Select(p => new MediaPathInfo(p)).ToArray()
            }
        };

        return new ScanContext(
            new ScanRequest { Mode = mode },
            root,
            Mock.Of<FileScanScope>(),
            new DirectoryService(fileSystem));
    }

    public static FileSystemMetadata Entry(string path, bool isDirectory = false)
        => new()
        {
            FullName = path,
            Name = Path.GetFileName(path),
            IsDirectory = isDirectory,
            Exists = true
        };
}
