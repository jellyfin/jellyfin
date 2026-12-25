using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// What the aggregators add to a plan and do at the end of a scan.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ByNameTests
{
    private const string A = "A (2000)/A (2000).mkv";
    private const string B = "B (2000)/B (2000).mkv";
    private const string Track = "Artist/Album/01 - Track.mp3";

    [Fact]
    public async Task NewNames_AreStoredInSameTransaction()
    {
        var library = CreateMovies();
        await using var host = await PersistenceHost.CreateAsync(library);

        var results = await host.ScanAsync();

        Assert.All(results.Skip(1), r => Assert.Empty(r.Inserted));
        Assert.Equal(["Comedy", "Drama"], GetNames<Genre>(host));
        Assert.Equal(["Studio"], GetNames<Studio>(host));
        Assert.Equal(["Actor", "Director"], GetNames<Person>(host));
        AssertAllNamesHaveItems(host);

        var genre = host.GetItems().OfType<Genre>().First(g => g.Name == "Drama");
        Assert.Equal((host.LibraryManager.GetGenreId("Drama"), Genre.GetPath("Drama"), genre.CreatePresentationUniqueKey()), (genre.Id, genre.Path, genre.PresentationUniqueKey));
        Assert.Equal(host.LibraryManager.GetStudioId("Studio"), host.GetItems().OfType<Studio>().Single().Id);
        Assert.All(host.GetItems().OfType<Person>(), p => Assert.Equal(host.LibraryManager.GetPersonId(p.Name), p.Id));

        // The server finds them instead of creating them again.
        Assert.Equal(genre.Id, host.LibraryManager.GetGenre("Drama").Id);
    }

    [Fact]
    public async Task UnusedNames_AreDeletedUnlessLocked()
    {
        var library = CreateMovies();
        await using var host = await PersistenceHost.CreateAsync(library);
        host.AddFile("Other (2000)/Other (2000).mkv", 7777);
        await host.ScanAsync();
        var locked = host.GetItems().OfType<Genre>().Single(g => g.Name == "Comedy");
        locked.IsLocked = true;
        var person = host.GetItems().OfType<Person>().Single(g => g.Name == "Director");
        person.IsLocked = true;
        host.Save(locked, person);

        host.Remove("A (2000)");
        await host.ScanAsync();

        // B has "Drama" and the actor.
        Assert.Equal(["Comedy", "Drama"], GetNames<Genre>(host));
        Assert.Equal(["Actor", "Director"], GetNames<Person>(host));
        Assert.Empty(GetNames<Studio>(host));

        host.Remove("B (2000)");
        await host.ScanAsync();

        Assert.Equal(["Comedy"], GetNames<Genre>(host));
        Assert.Equal(["Director"], GetNames<Person>(host));
    }

    [Theory]
    [InlineData(ScanStatus.Cancelled)]
    [InlineData(ScanStatus.Failed)]
    public async Task IncompleteScan_DeletesNoNames(ScanStatus status)
    {
        await using var host = await PersistenceHost.CreateAsync(CreateMovies());
        await host.ScanAsync();
        host.Remove("A (2000)");
        var (input, request) = await host.CreateInputAsync();
        var runner = host.GetService<PersistenceRunner>();
        Assert.Single((await runner.RunAsync(input, request, host.CreateScope(), CancellationToken.None)).Deleted);

        Assert.Empty(await runner.CompleteAsync(new ScanResult { Request = request, Status = status }, host.CreateScope(), CancellationToken.None));
        Assert.Equal(["Studio"], GetNames<Studio>(host));

        Assert.NotEmpty(await runner.CompleteAsync(new ScanResult { Request = request, Status = ScanStatus.Completed }, host.CreateScope(), CancellationToken.None));
        Assert.Empty(GetNames<Studio>(host));
    }

    [Fact]
    public async Task MissingNames_AreAddedAtTheEnd()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateMovies());
        await host.ScanAsync();
        var lost = host.GetItems().Where(i => i is Studio or Person).Select(i => i.Id).Order().ToList();
        host.GetService<IItemPersistenceService>().DeleteItem(lost);

        await host.ScanAsync();

        Assert.Equal(lost, host.GetItems().Where(i => i is Studio or Person).Select(i => i.Id).Order());
    }

    [Fact]
    public async Task PersonWithIdsAndImage_GetsThem()
    {
        var library = CreateMovies();
        library.People[A] = [CreatePerson("Actor", "1")];
        await using var host = await PersistenceHost.CreateAsync(library);
        await ScanAsync();

        var person = GetActor();
        Assert.Equal(("1", "http://localhost/1.jpg"), (person.GetProviderId(MetadataProvider.Tmdb), person.GetImagePath(ImageType.Primary)));

        // It has an image already, so only the ID is new.
        library.People[B] = [CreatePerson("Actor", "2")];
        host.FileSystem.AddFile(host.GetPath(B), 5000, DateTime.UtcNow);
        await ScanAsync();

        var updated = GetActor();
        Assert.Equal((person.Id, "2", "http://localhost/1.jpg"), (updated.Id, updated.GetProviderId(MetadataProvider.Tmdb), updated.GetImagePath(ImageType.Primary)));
        Assert.Contains("Updated Person Actor", host.Events);

        updated.IsLocked = true;
        host.Save(updated);
        await AddMovieAsync("C (2000)/C (2000).mkv", "3");
        Assert.Equal("2", GetActor().GetProviderId(MetadataProvider.Tmdb));

        updated.IsLocked = false;
        host.Save(updated);
        await AddMovieAsync("D (2000)/D (2000).mkv", "4");
        Assert.Equal("4", GetActor().GetProviderId(MetadataProvider.Tmdb));

        Task AddMovieAsync(string path, string personId)
        {
            library.SetMetadata(path, _ => { });
            library.People[path] = [CreatePerson("Actor", personId)];
            host.AddFile(path, 7000 + path[0]);
            return ScanAsync();
        }

        Person GetActor() => host.GetItems().OfType<Person>().Single(p => p.Name == "Actor");

        // Without the savers, which download the images.
        async Task ScanAsync()
        {
            var (input, request) = await host.CreateInputAsync();
            Assert.True((await host.GetService<PersistenceRunner>().RunAsync(input, request, host.CreateScope(), CancellationToken.None)).Committed);
        }
    }

    // The server finds a person by the ID that follows from the name in the credits, whatever name somebody gives the person.
    [Theory]
    [InlineData("Renamed", "Actor", ScanMode.ScanChanged)]
    [InlineData("Renamed", "Actor", ScanMode.ScanAll)]
    [InlineData("Renamed", "ACTOR", ScanMode.ScanChanged)]
    [InlineData("Director", "Actor", ScanMode.ScanChanged)]
    [InlineData("actor", "Actor", ScanMode.ScanChanged)]
    [InlineData("Actor", "Actor", ScanMode.ScanChanged)]
    public async Task RenamedPerson_IsStillInTheCredits(string newName, string creditedName, ScanMode mode)
    {
        var library = CreateMovies();
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var people = host.GetItems().OfType<Person>().ToDictionary(p => p.Name, p => p.Id);
        Rename(host, "Actor", newName);

        // One movie has changed, the other one is new.
        const string New = "C (2000)/C (2000).mkv";
        library.People[A] = [new PersonInfo { Name = creditedName, Type = PersonKind.Actor }, new PersonInfo { Name = "Director", Type = PersonKind.Director }];
        library.People[New] = [new PersonInfo { Name = creditedName, Type = PersonKind.Actor }];
        library.SetMetadata(New, _ => { });
        host.FileSystem.AddFile(host.GetPath(A), 5000, DateTime.UtcNow);
        host.AddFile(New, 7000);
        await host.ScanAsync(mode);

        Assert.Equal(people.Values.Order(), host.GetItems().OfType<Person>().Select(p => p.Id).Order());
        AssertRenamed(host, people["Actor"], newName);
        Assert.Equal([people["Actor"], people["Director"]], GetCredits(host, A));
        Assert.Equal([people["Actor"]], GetCredits(host, B));
        Assert.Equal([people["Actor"]], GetCredits(host, New));
    }

    // The provider writes the name in another way, so only its ID tells that it is the same person.
    [Theory]
    [InlineData("Renamed", "Aktor")]
    [InlineData("Renamed", "Renamed")]
    [InlineData("Actor", "Aktor")]
    public async Task RenamedPerson_IsFoundByProviderId(string newName, string creditedName)
    {
        var library = CreateMovies();
        library.People[A] = [CreatePerson("Actor", "1")];
        library.People[B] = [];
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var id = Assert.Single(host.GetItems().OfType<Person>()).Id;
        Rename(host, "Actor", newName);

        library.People[B] = [CreatePerson(creditedName, "1")];
        host.FileSystem.AddFile(host.GetPath(B), 5000, DateTime.UtcNow);
        await host.ScanAsync();

        Assert.Equal(id, Assert.Single(host.GetItems().OfType<Person>()).Id);
        AssertRenamed(host, id, newName);
        Assert.Equal([id], GetCredits(host, A));
        Assert.Equal([id], GetCredits(host, B));
    }

    [Fact]
    public async Task Artists_WithFolderAreNotAddedAgain()
    {
        var library = new FixtureLibrary("Music", CollectionType.music, Track + "\nArtist/Other/01 - Other.mp3");
        library.SetMetadata(Track, SetArtists);
        library.SetMetadata("Artist/Album", i => i.AddGenre("Rock"));
        await using var host = await PersistenceHost.CreateAsync(library);

        await host.ScanAsync();

        var artists = host.GetItems().OfType<MusicArtist>().ToDictionary(a => a.Name);
        Assert.Equal(["Artist", "Guest"], artists.Keys.Order());
        Assert.Equal((false, true), (artists["Artist"].IsAccessedByName, artists["Guest"].IsAccessedByName));
        Assert.Equal(host.LibraryManager.GetArtistId("Guest"), artists["Guest"].Id);
        Assert.Equal(["Rock"], GetNames<MusicGenre>(host));
        Assert.Empty(GetNames<Genre>(host));
        AssertAllNamesHaveItems(host);

        // Nobody has the guest any more, but the artist has a folder.
        host.Remove(Track);
        await host.ScanAsync();
        Assert.Equal(["Artist"], GetNames<MusicArtist>(host));

        static void SetArtists(BaseItem item)
        {
            ((Audio)item).Artists = ["Artist", "Guest"];
            ((Audio)item).AlbumArtists = ["artist"];
        }
    }

    [Fact]
    public async Task MoviesOfCollection_AreAddedToIt()
    {
        var collections = new Mock<ICollectionManager>();
        var collection = new BoxSet { Id = Guid.NewGuid(), Name = "Trilogy" };
        collections.Setup(m => m.CreateCollectionAsync(It.IsAny<CollectionCreationOptions>())).ReturnsAsync(collection);
        var library = CreateMovies();
        library.SetMetadata(A, i => ((Movie)i).CollectionName = "Trilogy");
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton(collections.Object));
        await host.ScanAsync();
        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).AutomaticallyAddToCollection = true;

        await host.ScanAsync();
        collections.Verify(m => m.CreateCollectionAsync(It.IsAny<CollectionCreationOptions>()), Times.Never);

        library.SetMetadata(B, i => ((Movie)i).CollectionName = "Trilogy");
        host.FileSystem.AddFile(host.GetPath(B), 5000, DateTime.UtcNow);
        await host.ScanAsync();

        var ids = new HashSet<Guid> { host.GetItem<Movie>(A).Id, host.GetItem<Movie>(B).Id };
        collections.Verify(m => m.CreateCollectionAsync(It.Is<CollectionCreationOptions>(o => o.Name == "Trilogy")), Times.Once);
        collections.Verify(m => m.AddToCollectionAsync(collection.Id, It.Is<IEnumerable<Guid>>(i => ids.SetEquals(i))), Times.Once);

        // Now it exists.
        host.Save(collection);
        await host.ScanAsync();
        collections.Verify(m => m.CreateCollectionAsync(It.IsAny<CollectionCreationOptions>()), Times.Once);
        collections.Verify(m => m.AddToCollectionAsync(collection.Id, It.IsAny<IEnumerable<Guid>>()), Times.Exactly(2));
    }

    /// <summary>
    /// Only what the changed items used can be unused now. Everything else on the server is too much to read for a single file.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task TargetedScan_DeletesNamesThatItMadeUnused()
    {
        const string New = "C (2002)/C (2002).mkv";
        var library = CreateMovies();
        library.People[A] = [.. library.People[A], new PersonInfo { Name = "Émile", Type = PersonKind.Actor }];
        library.People[B] = [new PersonInfo { Name = "Actor ", Type = PersonKind.Actor }, new PersonInfo { Name = "Émile", Type = PersonKind.Writer }];
        library.SetMetadata(New, i => (i.Genres, i.Studios) = (["Horror"], ["Studio"]));
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        host.Save(new Genre { Id = Guid.NewGuid(), Name = "Unused before", Path = "/genres/Unused before" });

        await ScanFolderAsync("B (2000)");
        Assert.DoesNotContain(host.Queries.Queries, q => q.Contains("\"Peoples\"", StringComparison.Ordinal) || q.Contains("\"ItemValues\"", StringComparison.Ordinal));

        host.AddFile(New);
        await ScanFolderAsync("C (2002)");
        Assert.Equal(["Comedy", "Drama", "Horror", "Unused before"], GetNames<Genre>(host));

        // B still has "Drama" and the actor, and C the studio.
        host.Remove("A (2000)");
        await ScanFolderAsync("A (2000)");
        Assert.Equal(["Drama", "Horror", "Unused before"], GetNames<Genre>(host));
        Assert.Equal(["Studio"], GetNames<Studio>(host));
        Assert.Equal(["Actor", "Émile"], GetNames<Person>(host));

        // Not deleted, but it has other names now.
        library.SetMetadata(B, i => i.AddGenre("Romance"));
        library.People[B] = [new PersonInfo { Name = "Actor", Type = PersonKind.Actor }];
        host.FileSystem.AddFile(host.GetPath(B), 5000, DateTime.UtcNow);
        await ScanFolderAsync("B (2000)", new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true });
        Assert.Equal(["Horror", "Romance", "Unused before"], GetNames<Genre>(host));
        Assert.Equal(["Actor"], GetNames<Person>(host));

        await host.ScanAsync();
        Assert.Equal(["Horror", "Romance"], GetNames<Genre>(host));
        AssertAllNamesHaveItems(host);

        Task ScanFolderAsync(string folder, ScanRefreshOptions? options = null)
            => host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(folder)], RefreshOptions = options ?? ScanRefreshOptions.Default });
    }

    [Fact]
    public async Task TargetedScan_DeletesUnusedArtistsAndMusicGenres()
    {
        const string Other = "Various/Compilation/01 - Song.mp3";
        var library = new FixtureLibrary("Music", CollectionType.music, Track + "\nArtist/Second/01 - Other.mp3\n" + Other);
        library.SetMetadata(Track, i => (((Audio)i).Artists, i.Genres) = (["Artist", "Guest"], ["Rock", "Pop"]));
        library.SetMetadata("Artist/Second/01 - Other.mp3", i => (((Audio)i).Artists, i.Genres) = (["Artist", "Björk"], ["Pop"]));
        library.SetMetadata(Other, i => (((Audio)i).Artists, i.Genres) = (["bjork"], ["Pop"]));
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        Assert.Contains("Guest", GetNames<MusicArtist>(host));
        var artist = host.GetItems().OfType<MusicArtist>().Single(a => a.Name.StartsWith('B', StringComparison.Ordinal) || a.Name.StartsWith('b', StringComparison.Ordinal));

        host.Remove(Track);
        await ScanArtistAsync();

        // The folder of the artist is still there.
        Assert.Equal(new[] { artist.Name, "Artist", "Various" }.Order(StringComparer.Ordinal), GetNames<MusicArtist>(host));
        Assert.Equal(artist.Id, host.GetItems().OfType<MusicArtist>().Single(a => a.Name == artist.Name).Id);

        // The artist has the genres of the songs too. The song that is left spells the name of the other artist differently.
        host.Remove("Artist");
        await ScanArtistAsync();
        Assert.Equal(new[] { artist.Name, "Various" }.Order(StringComparer.Ordinal), GetNames<MusicArtist>(host));
        Assert.Equal(["Pop"], GetNames<MusicGenre>(host));

        Task ScanArtistAsync() => host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Artist")] });
    }

    /// <summary>
    /// The movies that were there before are found without reading all of them.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task TargetedScan_AddsMovieToItsCollection()
    {
        const string Name = "Ocean's \"Trilogy\" & Müller";
        const string Other = "C (2002)/C (2002).mkv";
        const string Third = "D (2003)/D (2003).mkv";
        var collections = new Mock<ICollectionManager>();
        var collection = new BoxSet { Id = Guid.NewGuid(), Name = Name };
        collections.Setup(m => m.CreateCollectionAsync(It.IsAny<CollectionCreationOptions>())).ReturnsAsync(collection);
        var library = new FixtureLibrary("Movies", CollectionType.movies, A + "\n" + Other);
        library.SetMetadata(A, i => ((Movie)i).CollectionName = Name);
        library.SetMetadata(Other, i => ((Movie)i).CollectionName = "Other");
        library.SetMetadata(B, i => ((Movie)i).CollectionName = Name);
        library.SetMetadata(Third, i => ((Movie)i).CollectionName = Name);
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton(collections.Object));
        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).AutomaticallyAddToCollection = true;
        await host.ScanAsync();

        // One movie does not make a collection.
        host.FileSystem.AddFile(host.GetPath(Other), 5000, DateTime.UtcNow);
        await ScanFolderAsync("C (2002)");
        collections.VerifyNoOtherCalls();

        host.AddFile(B);
        await ScanFolderAsync("B (2000)");
        var ids = new HashSet<Guid> { host.GetItem<Movie>(A).Id, host.GetItem<Movie>(B).Id };
        collections.Verify(m => m.CreateCollectionAsync(It.Is<CollectionCreationOptions>(o => o.Name == Name)), Times.Once);
        collections.Verify(m => m.AddToCollectionAsync(collection.Id, It.Is<IEnumerable<Guid>>(i => i.Count() == 2 && ids.Contains(i.First()) && ids.Contains(i.Last()))), Times.Once);

        // Now it exists.
        host.Save(collection);
        host.AddFile(Third);
        await ScanFolderAsync("D (2003)");
        ids.Add(host.GetItem<Movie>(Third).Id);
        collections.Verify(m => m.AddToCollectionAsync(collection.Id, It.Is<IEnumerable<Guid>>(i => ids.SetEquals(i))), Times.Once);

        // It is in the same collection as before.
        host.FileSystem.AddFile(host.GetPath(B), 6000, DateTime.UtcNow.AddMinutes(1));
        await ScanFolderAsync("B (2000)");
        collections.VerifyNoOtherCalls();

        Task ScanFolderAsync(string folder) => host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(folder)] });
    }

    [Fact]
    public async Task Splashscreen_IsOnlyCreatedIfImagesChanged()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateMovies());
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(A);
        movie.SetImage(new ItemImageInfo { Path = "/poster.jpg", Type = ImageType.Primary }, 0);
        movie.SetImage(new ItemImageInfo { Path = "/backdrop.jpg", Type = ImageType.Backdrop }, 0);
        host.Save(movie);
        var runner = host.GetService<PersistenceRunner>();

        await runner.CompleteAsync(new ScanResult { Request = new ScanRequest() }, host.CreateScope(), CancellationToken.None);
        host.ImageEncoder.Verify(e => e.CreateSplashscreen(It.IsAny<IReadOnlyList<string>>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);

        await runner.CompleteAsync(new ScanResult { Request = new ScanRequest(), ImagesChanged = true }, host.CreateScope(), CancellationToken.None);
        host.ImageEncoder.Verify(e => e.CreateSplashscreen(new[] { "/poster.jpg" }, new[] { "/backdrop.jpg" }), Times.Once);
    }

    [Fact]
    public async Task NewNames_GetTheirMetadataOnceEverythingIsStored()
    {
        PersistenceHost? host = null;
        var refreshed = new List<string>();
        var isBroken = true;
        var library = CreateMovies();
        await using (host = await PersistenceHost.CreateAsync(library, s => s
            .AddSingleton<IMetadataProvider>(new FakeCustomProvider<Genre>("Images", AddImage))
            .AddSingleton<IMetadataProvider>(new FakeCustomProvider<Studio>("Images", AddImage))))
        {
            // A file that the library monitor found does not wait for this.
            await ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("B (2000)")] });
            Assert.Empty(refreshed);

            await ScanAsync(new ScanRequest());

            Assert.Equal(["Comedy 2", "Drama 2", "Studio 2"], refreshed);
            Assert.Equal(["/Comedy.jpg", "/Drama.jpg"], host.GetItems().OfType<Genre>().Select(g => g.GetImagePath(ImageType.Primary)).Order());
            Assert.False(host.GetItems().OfType<Studio>().Single().HasImage(ImageType.Primary));

            // Only what failed is tried again.
            refreshed.Clear();
            isBroken = false;
            await ScanAsync(new ScanRequest());
            await ScanAsync(new ScanRequest());

            Assert.Equal(["Studio 2"], refreshed);
            Assert.True(host.GetItems().OfType<Studio>().Single().HasImage(ImageType.Primary));
        }

        // One provider fails on purpose, which is logged.
        async Task ScanAsync(ScanRequest request) => Assert.Equal(ScanStatus.Completed, (await host!.Scanner.RunAsync(request, null, CancellationToken.None)).Status);

        ItemUpdateType AddImage(BaseItem item)
        {
            refreshed.Add($"{item.Name} {host!.GetItems().OfType<Movie>().Count()}");
            if (isBroken && item is Studio)
            {
                throw new InvalidOperationException("Not available");
            }

            item.SetImage(new ItemImageInfo { Path = $"/{item.Name}.jpg", Type = ImageType.Primary }, 0);
            return ItemUpdateType.ImageUpdate;
        }
    }

    [Fact]
    public async Task NewArtistsOfTracks_GetTheirMetadata()
    {
        var refreshed = new List<string>();
        var library = new FixtureLibrary("Music", CollectionType.music, Track);
        library.SetMetadata(Track, i => ((Audio)i).Artists = ["Artist", "Guest"]);
        await using var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IMetadataProvider>(new FakeCustomProvider<MusicArtist>("Overview", a =>
        {
            refreshed.Add(a.Name);
            a.Overview = "About " + a.Name;
            return ItemUpdateType.MetadataDownload;
        })));

        await host.ScanAsync();

        // The scan has been there for the one with a folder already.
        Assert.Equal(["Artist", "Guest"], refreshed);
        Assert.Equal(["About Artist", "About Guest"], host.GetItems().OfType<MusicArtist>().Select(a => a.Overview).Order());
    }

    /// <summary>
    /// The last movie or track of somebody is gone, but another file with them comes in later in the same scan.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NamesThatAreStillUsedAtTheEnd_AreNotDeletedAndAddedAgain()
    {
        const string NewMovie = "Z (2000)/Z (2000).mkv";
        var movies = CreateMovies();
        movies.SetMetadata(NewMovie, i => i.AddStudio("Studio"));
        movies.People[NewMovie] = [new PersonInfo { Name = "Director", Type = PersonKind.Director }];
        await using (var host = await PersistenceHost.CreateAsync(movies))
        {
            await AssertKeptAsync<Person>(host, "Director", () => Replace(host, "A (2000)", NewMovie));
        }

        const string NewTrack = "Other/Album/01 - Other.mp3";
        var music = new FixtureLibrary("Music", CollectionType.music, Track);
        music.SetMetadata(Track, i => ((Audio)i).Artists = ["Guest"]);
        music.SetMetadata(NewTrack, i => ((Audio)i).Artists = ["Guest"]);
        await using (var host = await PersistenceHost.CreateAsync(music))
        {
            await AssertKeptAsync<MusicArtist>(host, "Guest", () => Replace(host, "Artist", NewTrack));
        }

        static void Replace(PersistenceHost host, string removed, string added)
        {
            host.Remove(removed);
            host.AddFile(added, 4711);
        }

        static async Task AssertKeptAsync<T>(PersistenceHost host, string name, Action change)
            where T : BaseItem
        {
            await host.ScanAsync();
            var before = host.GetItems().OfType<T>().Single(i => i.Name == name);
            before.Overview = "Edited";
            host.Save(before);

            change();
            await host.ScanAsync();

            var after = host.GetItems().OfType<T>().Single(i => i.Name == name);
            Assert.Equal((before.Id, "Edited"), (after.Id, after.Overview));
            Assert.DoesNotContain(host.Events, e => e == $"Removed {typeof(T).Name} {name}" || e == $"Added {typeof(T).Name} {name}");
        }
    }

    /// <summary>
    /// An artist without a folder is another item than one with a folder, but what users did with the artist stays.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ArtistWhoLosesTheFolder_StaysUnderTheName()
    {
        const string Compilation = "Various/Compilation/01 - Song.mp3";
        var library = new FixtureLibrary("Music", CollectionType.music, Track + "\n" + Compilation);
        library.SetMetadata(Track, i => ((Audio)i).Artists = ["Artist"]);
        library.SetMetadata(Compilation, i => ((Audio)i).Artists = ["Artist"]);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        await host.SetPlayedAsync(host.GetItems().OfType<MusicArtist>().Single(a => a.Name == "Artist"));

        host.Remove("Artist");
        await host.ScanAsync();

        var artist = host.GetItems().OfType<MusicArtist>().Single(a => a.Name == "Artist");
        Assert.True(artist.IsAccessedByName);
        Assert.True(host.IsPlayed(artist), string.Join("; ", host.Events));
    }

    private static FixtureLibrary CreateMovies()
    {
        var library = new FixtureLibrary("Movies", CollectionType.movies, A + "\n" + B);
        library.SetMetadata(A, i =>
        {
            i.AddGenre("Drama");
            i.AddGenre("Comedy");
            i.AddStudio("Studio");
        });
        library.SetMetadata(B, i => i.AddGenre("Drama"));
        library.People[A] = [new PersonInfo { Name = "Actor", Type = PersonKind.Actor }, new PersonInfo { Name = "Director ", Type = PersonKind.Director }];
        library.People[B] = [new PersonInfo { Name = "Actor", Type = PersonKind.Actor }];
        return library;
    }

    private static PersonInfo CreatePerson(string name, string id)
        => new() { Name = name, Type = PersonKind.Actor, ImageUrl = $"http://localhost/{id}.jpg", ProviderIds = new Dictionary<string, string> { ["Tmdb"] = id } };

    // As the metadata editor does it.
    private static void Rename(PersistenceHost host, string name, string newName)
    {
        var person = host.GetItems().OfType<Person>().Single(p => p.Name == name);
        (person.Name, person.Overview) = (newName, "Written by the user");
        host.Save(person);
    }

    private static void AssertRenamed(PersistenceHost host, Guid id, string name)
    {
        var person = host.GetItems().OfType<Person>().Single(p => p.Id.Equals(id));
        Assert.Equal((name, "Written by the user"), (person.Name, person.Overview));
    }

    // Who a client shows for a movie.
    private static IEnumerable<Guid?> GetCredits(PersistenceHost host, string path)
        => host.LibraryManager.GetPeople(host.GetItem<Movie>(path)).Select(p => host.LibraryManager.GetPerson(p.Name)?.Id);

    private static List<string> GetNames<T>(PersistenceHost host)
        where T : BaseItem
        => host.GetItems().OfType<T>().Select(i => i.Name).Order(StringComparer.Ordinal).ToList();

    // Each name that an item has needs an item of its own.
    private static void AssertAllNamesHaveItems(PersistenceHost host)
    {
        var repository = host.GetService<IItemRepository>();
        Assert.Equal(repository.GetGenreNames().Order(StringComparer.Ordinal), GetNames<Genre>(host));
        Assert.Equal(repository.GetMusicGenreNames().Order(StringComparer.Ordinal), GetNames<MusicGenre>(host));
        Assert.Equal(repository.GetStudioNames().Order(StringComparer.Ordinal), GetNames<Studio>(host));
        Assert.Equal(repository.GetAllArtistNames().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal), GetNames<MusicArtist>(host));
        Assert.Equal(host.LibraryManager.GetPeopleNames(new InternalPeopleQuery()).Order(StringComparer.Ordinal), GetNames<Person>(host));
    }
}
