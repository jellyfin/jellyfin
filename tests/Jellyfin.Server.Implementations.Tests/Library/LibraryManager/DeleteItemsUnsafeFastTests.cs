using System;
using System.Collections.Generic;
using System.IO;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Sorting;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library.LibraryManager;

[Collection("LibraryManagerTests")]
public sealed class DeleteItemsUnsafeFastTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _peopleRoot;
    private readonly string _metadataRoot;
    private readonly Mock<IItemRepository> _itemRepositoryMock;
    private readonly Mock<IItemPersistenceService> _persistenceServiceMock;
    private readonly Emby.Server.Implementations.Library.LibraryManager _libraryManager;
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IItemRepository? _previousItemRepository;
    private readonly IServerConfigurationManager? _previousConfigManager;
    private readonly IFileSystem? _previousFileSystem;

    public DeleteItemsUnsafeFastTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "jellyfin-19056-" + Guid.NewGuid().ToString("N"));
        _metadataRoot = Path.Combine(_tempRoot, "metadata");
        _peopleRoot = Path.Combine(_metadataRoot, "People");
        Directory.CreateDirectory(_peopleRoot);

        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());

        var appHostMock = fixture.Freeze<Mock<IServerApplicationHost>>();
        appHostMock
            .Setup(h => h.ExpandVirtualPath(It.IsAny<string>()))
            .Returns<string>(path => path is null
                ? null!
                : path.Replace("%MetadataPath%", _metadataRoot, StringComparison.OrdinalIgnoreCase)
                    .Replace("%AppDataPath%", _tempRoot, StringComparison.OrdinalIgnoreCase));

        var configMock = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configMock.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns(_tempRoot);
        configMock.Setup(c => c.ApplicationPaths.InternalMetadataPath).Returns(_metadataRoot);
        configMock.Setup(c => c.ApplicationPaths.PeoplePath).Returns(_peopleRoot);
        configMock.Setup(c => c.ApplicationPaths.ArtistsPath).Returns(Path.Combine(_metadataRoot, "artists"));
        configMock.Setup(c => c.ApplicationPaths.GenrePath).Returns(Path.Combine(_metadataRoot, "Genre"));
        configMock.Setup(c => c.ApplicationPaths.MusicGenrePath).Returns(Path.Combine(_metadataRoot, "MusicGenre"));
        configMock.Setup(c => c.ApplicationPaths.StudioPath).Returns(Path.Combine(_metadataRoot, "Studio"));
        configMock.Setup(c => c.ApplicationPaths.YearPath).Returns(Path.Combine(_metadataRoot, "Year"));
        configMock.Setup(c => c.ApplicationPaths.VirtualInternalMetadataPath).Returns("%MetadataPath%");
        configMock.Setup(c => c.ApplicationPaths.VirtualDataPath).Returns("%AppDataPath%");

        _itemRepositoryMock = fixture.Freeze<Mock<IItemRepository>>();
        _itemRepositoryMock.Setup(r => r.GetItemList(It.IsAny<InternalItemsQuery>())).Returns([]);

        _persistenceServiceMock = fixture.Freeze<Mock<IItemPersistenceService>>();

        var fileSystemMock = fixture.Freeze<Mock<IFileSystem>>();
        fileSystemMock
            .Setup(f => f.GetFileSystemInfo(It.IsAny<string>()))
            .Returns<string>(path => new FileSystemMetadata
            {
                FullName = path,
                IsDirectory = Directory.Exists(path),
                Exists = Directory.Exists(path) || File.Exists(path)
            });

        _libraryManager = fixture.Build<Emby.Server.Implementations.Library.LibraryManager>()
            .Do(s => s.AddParts(
                fixture.Create<IEnumerable<IResolverIgnoreRule>>(),
                [],
                fixture.Create<IEnumerable<IIntroProvider>>(),
                fixture.Create<IEnumerable<IBaseItemComparer>>(),
                fixture.Create<IEnumerable<ILibraryPostScanTask>>()))
            .Create();

        _previousLibraryManager = BaseItem.LibraryManager;
        _previousItemRepository = BaseItem.ItemRepository;
        _previousConfigManager = BaseItem.ConfigurationManager;
        _previousFileSystem = BaseItem.FileSystem;

        BaseItem.LibraryManager = _libraryManager;
        BaseItem.ItemRepository = _itemRepositoryMock.Object;
        BaseItem.ConfigurationManager = configMock.Object;
        BaseItem.FileSystem = fileSystemMock.Object;
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ItemRepository = _previousItemRepository!;
        BaseItem.ConfigurationManager = _previousConfigManager!;
        BaseItem.FileSystem = _previousFileSystem!;

        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private string CreatePersonFolderWithImage(string folderName)
    {
        var dir = Path.Combine(_peopleRoot, folderName[..1], folderName);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "folder.jpg"), "fake-image");
        return dir;
    }

    private void SetupRepositoryPeople(params Person[] people)
    {
        _itemRepositoryMock
            .Setup(r => r.GetItemList(It.Is<InternalItemsQuery>(q => q.IncludeItemTypes.Length > 0)))
            .Returns(people);
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SharedPersonFolder_PreservesLivePersonFolder()
    {
        var sharedPath = CreatePersonFolderWithImage("50 Cent");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "50 Cent", Path = sharedPath };
        var livePerson = new Person { Id = Guid.NewGuid(), Name = "50 Cent", Path = sharedPath };

        SetupRepositoryPeople(deadPerson, livePerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(deadPerson.Id))), Times.Once);
        Assert.True(Directory.Exists(sharedPath));
        Assert.True(File.Exists(Path.Combine(sharedPath, "folder.jpg")));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SharedPersonFolderDifferingCase_PreservesLivePersonFolder()
    {
        var sharedPath = CreatePersonFolderWithImage("50 Cent");
        var livePathDifferentCase = Path.Combine(_peopleRoot, "5", "50 cent");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "50 Cent", Path = sharedPath };
        var livePerson = new Person { Id = Guid.NewGuid(), Name = "50 cent", Path = livePathDifferentCase };

        SetupRepositoryPeople(deadPerson, livePerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(sharedPath));
        Assert.True(File.Exists(Path.Combine(sharedPath, "folder.jpg")));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SharedPersonFolderWithVirtualPlaceholderOnLiveItem_PreservesLivePersonFolder()
    {
        var sharedPath = CreatePersonFolderWithImage("Virtual Live");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Virtual Live", Path = sharedPath };
        var livePerson = new Person { Id = Guid.NewGuid(), Name = "Virtual Live", Path = "%MetadataPath%/People/V/Virtual Live" };

        SetupRepositoryPeople(deadPerson, livePerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(sharedPath));
        Assert.True(File.Exists(Path.Combine(sharedPath, "folder.jpg")));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SharedPersonFolderWithTrailingSeparator_PreservesLivePersonFolder()
    {
        var sharedPath = CreatePersonFolderWithImage("Trailing Person");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Trailing Person", Path = sharedPath + Path.DirectorySeparatorChar };
        var livePerson = new Person { Id = Guid.NewGuid(), Name = "Trailing Person", Path = sharedPath };

        SetupRepositoryPeople(deadPerson, livePerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(sharedPath));
        Assert.True(File.Exists(Path.Combine(sharedPath, "folder.jpg")));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_BothSharingItemsDeletedInSameBatch_DeletesFolder()
    {
        var sharedPath = CreatePersonFolderWithImage("Both Dead");
        var deadOne = new Person { Id = Guid.NewGuid(), Name = "Both Dead", Path = sharedPath };
        var deadTwo = new Person { Id = Guid.NewGuid(), Name = "Both Dead", Path = sharedPath };

        SetupRepositoryPeople(deadOne, deadTwo);

        _libraryManager.DeleteItemsUnsafeFast([deadOne, deadTwo], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(
            p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 2)),
            Times.Once);
        Assert.False(Directory.Exists(sharedPath));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_ExclusiveOrphanPersonFolder_DeletesFolder()
    {
        var orphanPath = CreatePersonFolderWithImage("Orphan Person");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Orphan Person", Path = orphanPath };

        SetupRepositoryPeople(deadPerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(deadPerson.Id))), Times.Once);
        _itemRepositoryMock.Verify(r => r.GetItemIdsList(It.IsAny<InternalItemsQuery>()), Times.Never);
        Assert.False(Directory.Exists(orphanPath));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_MissingFolder_DoesNotThrow()
    {
        var missingPath = Path.Combine(_peopleRoot, "M", "Missing Person");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Missing Person", Path = missingPath };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(deadPerson.Id))), Times.Once);
    }

    [Fact]
    public void DeleteItemsUnsafeFast_PeopleRootPath_PreservesRootFolder()
    {
        var sentinelFile = Path.Combine(_peopleRoot, "keep.txt");
        File.WriteAllText(sentinelFile, "keep");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "InvalidName", Path = _peopleRoot };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(_peopleRoot));
        Assert.True(File.Exists(sentinelFile));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SiblingPrefixFolder_DeletesOrphanOnly()
    {
        var siblingRoot = Path.Combine(_metadataRoot, "People2");
        var orphanPath = Path.Combine(siblingRoot, "O", "Other");
        Directory.CreateDirectory(orphanPath);
        File.WriteAllText(Path.Combine(orphanPath, "folder.jpg"), "fake");
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Other", Path = orphanPath };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.False(Directory.Exists(orphanPath));
        Assert.True(Directory.Exists(_peopleRoot));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_UnexpandedVirtualPath_SkipsDelete()
    {
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Virtual", Path = "%MetadataPath%/People/V/Virtual" };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(deadPerson.Id))), Times.Once);
        Assert.True(Directory.Exists(_peopleRoot));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_RelativePath_SkipsDelete()
    {
        var relativeTarget = Path.Combine(_tempRoot, "relative-should-stay");
        Directory.CreateDirectory(relativeTarget);
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Relative", Path = "relative/path" };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        _persistenceServiceMock.Verify(p => p.DeleteItem(It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 1 && ids[0].Equals(deadPerson.Id))), Times.Once);
        Assert.True(Directory.Exists(relativeTarget));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SymlinkPersonFolder_PreservesTargetContents()
    {
        var targetDir = Path.Combine(_tempRoot, "real-target");
        Directory.CreateDirectory(targetDir);
        var targetImage = Path.Combine(targetDir, "folder.jpg");
        File.WriteAllText(targetImage, "target-image");

        var linkDir = Path.Combine(_peopleRoot, "S", "Symlink Person");
        Directory.CreateDirectory(Path.GetDirectoryName(linkDir)!);
        Directory.CreateSymbolicLink(linkDir, targetDir);

        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Symlink Person", Path = linkDir };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(targetDir));
        Assert.True(File.Exists(targetImage));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_SymlinkParentFolder_PreservesTargetContents()
    {
        var externalBucket = Path.Combine(_tempRoot, "external-letter-P");
        var personInExternal = Path.Combine(externalBucket, "ParentLink Person");
        Directory.CreateDirectory(personInExternal);
        var targetImage = Path.Combine(personInExternal, "folder.jpg");
        File.WriteAllText(targetImage, "external-image");

        var letterLink = Path.Combine(_peopleRoot, "P");
        Directory.CreateSymbolicLink(letterLink, externalBucket);

        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "ParentLink Person", Path = Path.Combine(letterLink, "ParentLink Person") };

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(personInExternal));
        Assert.True(File.Exists(targetImage));
    }

    [Fact]
    public void DeleteItemsUnsafeFast_AncestorOfLivePersonFolder_PreservesLivePersonFolder()
    {
        var livePath = CreatePersonFolderWithImage("Parent Person");
        var bucketPath = Path.GetDirectoryName(livePath)!;
        var deadPerson = new Person { Id = Guid.NewGuid(), Name = "Parent Person", Path = bucketPath };
        var livePerson = new Person { Id = Guid.NewGuid(), Name = "Parent Person", Path = livePath };

        SetupRepositoryPeople(deadPerson, livePerson);

        _libraryManager.DeleteItemsUnsafeFast([deadPerson], deleteSourceFiles: true);

        Assert.True(Directory.Exists(livePath));
        Assert.True(File.Exists(Path.Combine(livePath, "folder.jpg")));
    }
}
