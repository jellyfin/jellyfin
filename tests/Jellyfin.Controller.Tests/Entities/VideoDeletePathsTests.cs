using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public class VideoDeletePathsTests
{
    private const string FolderPath = "/media/home/user_a";
    private const string VideoPath = FolderPath + "/movie.mp4";

    [Fact]
    public void GetDeletePaths_SingleVideoWithSubfolders_DeletesOnlyVideoAndItsSidecars()
    {
        var video = CreateVideo(
            [
                FileEntry("movie.mp4"),
                FileEntry("movie.nfo"),
                FileEntry("movie.en.srt"),
                FileEntry("movie.ass"),
                FileEntry("poster.jpg"),
                DirectoryEntry("Videos"),
                DirectoryEntry("Photos")
            ]);
        video.SubtitleFiles = [FolderPath + "/movie.ass"];

        var deletePaths = GetDeletePathNames(video);

        Assert.Equal(
            [VideoPath, FolderPath + "/movie.nfo", FolderPath + "/movie.en.srt", FolderPath + "/movie.ass", FolderPath + "/poster.jpg"],
            deletePaths);
    }

    [Fact]
    public void GetDeletePaths_SingleVideoWithPhoto_DeletesOnlyVideo()
    {
        var video = CreateVideo([FileEntry("movie.mp4"), FileEntry("photo_1.jpg")]);

        var deletePaths = GetDeletePathNames(video);

        Assert.Equal([VideoPath], deletePaths);
    }

    [Fact]
    public void GetDeletePaths_SingleVideoWithOnlySidecars_DeletesFolder()
    {
        var video = CreateVideo(
            [
                FileEntry("movie.mp4"),
                FileEntry("movie.nfo"),
                FileEntry("movie-poster.jpg"),
                FileEntry("movie.en.srt"),
                FileEntry("poster.jpg"),
                FileEntry("fanart.jpg"),
                DirectoryEntry("movie.trickplay")
            ]);

        var deletePaths = video.GetDeletePaths().ToList();

        var deletePath = Assert.Single(deletePaths);
        Assert.True(deletePath.IsDirectory);
        Assert.Equal(FolderPath, Normalize(deletePath.FullName));
    }

    [Fact]
    public void GetDeletePaths_SingleVideoAlone_DeletesFolder()
    {
        var video = CreateVideo([FileEntry("movie.mp4")]);

        var deletePaths = video.GetDeletePaths().ToList();

        var deletePath = Assert.Single(deletePaths);
        Assert.True(deletePath.IsDirectory);
        Assert.Equal(FolderPath, Normalize(deletePath.FullName));
    }

    [Fact]
    public void GetDeletePaths_MixedFolder_DeletesOnlyVideoAndItsSidecars()
    {
        var video = CreateVideo([FileEntry("movie.mp4"), FileEntry("recording_2.mp4")]);
        video.IsInMixedFolder = true;

        var deletePaths = GetDeletePathNames(video);

        Assert.Equal([VideoPath, FolderPath + "/movie.nfo"], deletePaths);
    }

    [Fact]
    public void GetDeletePaths_AlternateVersionPresent_DoesNotDeleteFolderOrAlternate()
    {
        var video = CreateVideo(
            [
                FileEntry("movie.mp4"),
                FileEntry("movie.nfo"),
                FileEntry("movie - 1080p.mp4"),
                FileEntry("movie - 1080p.nfo")
            ]);
        video.LocalAlternateVersions = [FolderPath + "/movie - 1080p.mp4"];

        var deletePaths = GetDeletePathNames(video);

        Assert.Equal([VideoPath, FolderPath + "/movie.nfo"], deletePaths);
    }

    [Fact]
    public void GetDeletePaths_StackedVideoWithSubfolder_DeletesAllPartsOnly()
    {
        var video = CreateVideo(
            [
                FileEntry("movie-cd1.mp4"),
                FileEntry("movie-cd2.mp4"),
                DirectoryEntry("Videos")
            ],
            FolderPath + "/movie-cd1.mp4");
        video.AdditionalParts = [FolderPath + "/movie-cd2.mp4"];

        var deletePaths = GetDeletePathNames(video);

        Assert.Equal([FolderPath + "/movie-cd1.mp4", FolderPath + "/movie-cd2.mp4"], deletePaths);
    }

    [Fact]
    public void GetDeletePaths_DiscStructure_DeletesFolder()
    {
        var video = CreateVideo([DirectoryEntry("BDMV")], FolderPath);
        video.VideoType = VideoType.BluRay;

        var deletePaths = video.GetDeletePaths().ToList();

        var deletePath = Assert.Single(deletePaths);
        Assert.True(deletePath.IsDirectory);
        Assert.Equal(FolderPath, Normalize(deletePath.FullName));
    }

    [Fact]
    public void GetDeletePaths_FolderCannotBeInspected_DeletesOnlyVideo()
    {
        var previousFileSystem = BaseItem.FileSystem;
        var previousLogger = BaseItem.Logger;
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFileSystemEntries(It.IsAny<string>(), It.IsAny<bool>()))
            .Throws(new IOException("Simulated directory read failure"));
        fileSystem.Setup(x => x.GetFileSystemInfo(It.IsAny<string>()))
            .Returns((string path) => new FileSystemMetadata { FullName = path, IsDirectory = false });
        try
        {
            BaseItem.FileSystem = fileSystem.Object;
            BaseItem.Logger = NullLogger<BaseItem>.Instance;
            var video = new Video { Path = VideoPath, IsInMixedFolder = false };

            var deletePaths = GetDeletePathNames(video);

            Assert.Equal([VideoPath], deletePaths);
        }
        finally
        {
            BaseItem.FileSystem = previousFileSystem;
            BaseItem.Logger = previousLogger;
        }
    }

    private static Video CreateVideo(List<FileSystemMetadata> entries, string videoPath = VideoPath)
    {
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.GetFileSystemEntries(It.IsAny<string>(), It.IsAny<bool>()))
            .Returns(entries);
        fileSystem.Setup(x => x.GetFileSystemInfo(It.IsAny<string>()))
            .Returns((string path) => new FileSystemMetadata { FullName = path, IsDirectory = false });
        fileSystem.Setup(x => x.GetFiles(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<bool>(), It.IsAny<bool>()))
            .Returns([FileEntry("movie.nfo")]);
        BaseItem.FileSystem = fileSystem.Object;

        return new Video { Path = videoPath, IsInMixedFolder = false };
    }

    private static FileSystemMetadata FileEntry(string name)
        => new() { FullName = FolderPath + "/" + name, IsDirectory = false };

    private static FileSystemMetadata DirectoryEntry(string name)
        => new() { FullName = FolderPath + "/" + name, IsDirectory = true };

    private static List<string> GetDeletePathNames(Video video)
        => video.GetDeletePaths().Select(path => Normalize(path.FullName)).ToList();

    private static string Normalize(string path) => path.Replace('\\', '/');
}
