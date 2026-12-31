using System;
using System.IO;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library.Validators;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

/// <summary>
/// End-to-end coverage: after an id-scheme change the same person can exist under an old and a
/// new id, both pointing at one metadata folder. The people validator deletes the stale row when
/// nothing credits it any more; that deletion must not remove the folder the live person still uses.
/// </summary>
public sealed class PeopleValidatorDuplicatePersonTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public PeopleValidatorDuplicatePersonTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Run_KeepsMetadataFolder_WhenALivePersonSharesItWithADeadDuplicate()
    {
        _ = _factory.CreateClient();

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        const string personName = "E2E Duplicate Person";

        // A credit for the person makes it live; UpdatePeople creates the Person item and its folder.
        var movie = new Movie
        {
            Id = Guid.NewGuid(),
            Name = "E2E Duplicate Movie",
            Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mkv")
        };
        libraryManager.CreateItem(movie, null);
        libraryManager.UpdatePeople(movie, [new PersonInfo { Name = personName, Type = PersonKind.Actor }]);

        var livePerson = libraryManager.GetPerson(personName);
        Assert.NotNull(livePerson);

        // The stale duplicate: an id from before the scheme change, same name, same folder.
        var stalePerson = new Person
        {
            Id = Guid.NewGuid(),
            Name = personName,
            Path = livePerson.Path,
            DateCreated = DateTime.UtcNow,
            DateModified = DateTime.UtcNow
        };
        libraryManager.CreateItem(stalePerson, null);

        // An image inside the shared folder that must survive the sweep of dead persons.
        await File.WriteAllTextAsync(Path.Combine(livePerson.Path, "folder.jpg"), "not really an image", TestContext.Current.CancellationToken);

        var validator = new PeopleValidator(libraryManager, NullLogger<PeopleValidator>.Instance);
        await validator.Run(new Progress<double>(), TestContext.Current.CancellationToken);

        // The stale row is gone from the database...
        Assert.Null(libraryManager.GetItemById(stalePerson.Id));

        // ...the live person survives and keeps the folder and its image.
        var survivor = libraryManager.GetPerson(personName);
        Assert.NotNull(survivor);
        Assert.NotEqual(stalePerson.Id, survivor.Id);
        Assert.True(Directory.Exists(livePerson.Path), "the metadata folder shared with the live person must not be deleted");
        Assert.True(File.Exists(Path.Combine(livePerson.Path, "folder.jpg")), "the image inside the shared folder must not be deleted");
    }
}
