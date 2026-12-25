using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Architecture;

/// <summary>
/// Only Stage 4 stores items. <see cref="StageIsolationTests"/> checks what the stages use themselves, and this what the entities and
/// services they use do.
/// </summary>
[Collection(ServerHostTests.Name)]
public class StageWriteTests
{
    // The library manager creates the folder of a new artist on the disk. This one exists, so a violation leaves nothing there.
    private static readonly string _artistFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    [Theory]
    [InlineData(CollectionType.movies, "Movie (2000)/Movie (2000).mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv")]
    [InlineData(CollectionType.music, "Artist/Album/1.mp3")]
    [InlineData(CollectionType.music, "Album/1.mp3")]
    [InlineData(CollectionType.music, "Album/CD1/1.mp3")]
    [InlineData(CollectionType.musicvideos, "Artist/Song.mkv")]
    [InlineData(CollectionType.homevideos, "Holiday/1.jpg")]
    [InlineData(CollectionType.books, "Author/Book.epub")]
    [InlineData(null, "Mixed/Show S01E01.mkv")]
    public async Task StagesBeforePersistence_WriteNothing(CollectionType? type, string file)
    {
        var library = new FixtureLibrary("Library", type, file);
        library.SetMetadata(file, i =>
        {
            (i.Genres, i.Studios, i.ProductionYear) = (["Genre"], ["Studio"], 2000);
            if (i is Audio song)
            {
                (song.Album, song.Artists, song.AlbumArtists) = ("Album", ["Guest"], [Path.GetFileName(_artistFolder)]);
            }
        });
        await using var host = await PersistenceHost.CreateAsync(library);
        Mock.Get(host.GetService<IServerApplicationPaths>()).Setup(p => p.ArtistsPath).Returns(Path.GetDirectoryName(_artistFolder)!);
        await AssertWritesNothingAsync(ScanMode.ScanChanged);

        await host.ScanAsync();
        host.Events.Clear();
        await AssertWritesNothingAsync(ScanMode.ScanAll);

        async Task AssertWritesNothingAsync(ScanMode mode)
        {
            var before = await GetSnapshotAsync();

            var (input, _) = await host.CreateInputAsync(mode);

            Assert.Single(input.Items);
            Assert.Empty(host.Events);
            Assert.Equal(before, await GetSnapshotAsync());
        }

        async Task<IReadOnlySet<string>> GetSnapshotAsync()
        {
            await using var context = host.CreateDbContext();
            return await DatabaseSnapshot.CreateAsync(context, library);
        }
    }
}
