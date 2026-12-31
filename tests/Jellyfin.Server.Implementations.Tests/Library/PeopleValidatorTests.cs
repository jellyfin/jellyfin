using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library.Validators;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

/// <summary>
/// Tests for how the people validator deletes dead person items. The same person can exist
/// under an old and a new id at once, both pointing at one metadata folder; deleting the
/// stale row must not remove the folder the live person still uses.
/// </summary>
public class PeopleValidatorTests
{
    private const string PersonName = "Test Actor";

    [Fact]
    public async Task Run_Should_NotDeleteSourceFiles_WhenDeadPersonSharesFolderWithLivePerson()
    {
        var liveId = Guid.NewGuid();
        var deadId = Guid.NewGuid();
        var livePerson = CreatePerson(liveId, PersonName);
        var deadPerson = CreatePerson(deadId, PersonName);

        var (libraryManager, deleteCalls) = SetupRun(
            creditNames: [PersonName],
            existingIds: [liveId, deadId],
            currentPersonId: liveId,
            persons: new Dictionary<Guid, Person> { [liveId] = livePerson, [deadId] = deadPerson },
            getPersonResult: livePerson);

        await new PeopleValidator(libraryManager.Object, NullLogger<PeopleValidator>.Instance)
            .Run(new Progress<double>(), CancellationToken.None);

        var call = Assert.Single(deleteCalls);
        Assert.False(call.DeleteSourceFiles, "the dead person shares its folder with a live person, source files must survive");
        Assert.Contains(deadId, call.Ids);
        Assert.DoesNotContain(liveId, call.Ids);
    }

    [Fact]
    public async Task Run_Should_DeleteSourceFiles_WhenNoLivePersonUsesTheFolder()
    {
        var deadId = Guid.NewGuid();
        var deadPerson = CreatePerson(deadId, PersonName);

        var (libraryManager, deleteCalls) = SetupRun(
            creditNames: [],
            existingIds: [deadId],
            currentPersonId: Guid.NewGuid(),
            persons: new Dictionary<Guid, Person> { [deadId] = deadPerson },
            getPersonResult: null);

        await new PeopleValidator(libraryManager.Object, NullLogger<PeopleValidator>.Instance)
            .Run(new Progress<double>(), CancellationToken.None);

        var call = Assert.Single(deleteCalls);
        Assert.True(call.DeleteSourceFiles);
        Assert.Contains(deadId, call.Ids);
    }

    [Fact]
    public async Task Run_Should_DeleteSourceFiles_WhenDeadPersonIsTheCurrentOneForItsName()
    {
        var deadId = Guid.NewGuid();
        var deadPerson = CreatePerson(deadId, PersonName);

        var (libraryManager, deleteCalls) = SetupRun(
            creditNames: [],
            existingIds: [deadId],
            currentPersonId: deadId,
            persons: new Dictionary<Guid, Person> { [deadId] = deadPerson },
            getPersonResult: deadPerson);

        await new PeopleValidator(libraryManager.Object, NullLogger<PeopleValidator>.Instance)
            .Run(new Progress<double>(), CancellationToken.None);

        var call = Assert.Single(deleteCalls);
        Assert.True(call.DeleteSourceFiles);
        Assert.Contains(deadId, call.Ids);
    }

    private static Person CreatePerson(Guid id, string name) => new Person
    {
        Id = id,
        Name = name,
        DateLastRefreshed = DateTime.UtcNow
    };

    private static (Mock<ILibraryManager> LibraryManager, List<DeleteCall> DeleteCalls) SetupRun(
        IReadOnlyList<string> creditNames,
        IReadOnlyList<Guid> existingIds,
        Guid currentPersonId,
        IReadOnlyDictionary<Guid, Person> persons,
        Person? getPersonResult)
    {
        var deleteCalls = new List<DeleteCall>();
        var libraryManager = new Mock<ILibraryManager>();

        libraryManager.Setup(m => m.GetPeopleNames(It.IsAny<InternalPeopleQuery>())).Returns(creditNames);
        libraryManager.Setup(m => m.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns(existingIds);
        libraryManager.Setup(m => m.GetPersonId(PersonName)).Returns(currentPersonId);
        libraryManager.Setup(m => m.GetPerson(PersonName)).Returns(getPersonResult);
        libraryManager.Setup(m => m.GetOrCreatePerson(PersonName)).Returns(() => persons[currentPersonId]);
        foreach (var (id, person) in persons)
        {
            libraryManager.Setup(m => m.GetItemById(id)).Returns(person);
        }

        libraryManager
            .Setup(m => m.DeleteItemsUnsafeFast(It.IsAny<IReadOnlyCollection<BaseItem>>(), It.IsAny<bool>()))
            .Callback<IReadOnlyCollection<BaseItem>, bool>((items, deleteSourceFiles) =>
                deleteCalls.Add(new DeleteCall(items.Select(i => i.Id).ToList(), deleteSourceFiles)));

        return (libraryManager, deleteCalls);
    }

    private sealed record DeleteCall(List<Guid> Ids, bool DeleteSourceFiles);
}
