using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library.Validators;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Runs the people clean-up against SQLite: the merge of credits that differ only in spelling, and the
/// link of credits that have no person yet.
/// </summary>
public sealed class PeopleValidationTaskTests : SqliteDbTestFixture
{
    private static readonly Guid _movieId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _personId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly ItemTypeLookup _lookup = new();
    private readonly PeopleRepository _peopleRepository;
    private readonly Mock<ILibraryManager> _libraryManager = new();

    public PeopleValidationTaskTests()
    {
        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.Add(new BaseItemEntity { Id = _movieId, Type = _lookup.BaseItemKindNames[BaseItemKind.Movie], Name = "Movie" });
            ctx.SaveChanges();
        }

        _peopleRepository = new PeopleRepository(CreateDbContextFactory(), _lookup, new Mock<IItemQueryHelpers>().Object);
        _libraryManager.Setup(l => l.DeleteOrphanedCredits()).Returns(_peopleRepository.DeleteOrphanedCredits);
        _libraryManager.Setup(l => l.GetUnlinkedPeopleNames()).Returns(_peopleRepository.GetUnlinkedPeopleNames);
        _libraryManager
            .Setup(l => l.LinkPeopleToItem(It.IsAny<string>(), It.IsAny<Guid>()))
            .Returns<string, Guid>(_peopleRepository.LinkPeopleToItem);
        _libraryManager.Setup(l => l.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(new List<BaseItem>());
        _libraryManager.Setup(l => l.GetItemIds(It.IsAny<InternalItemsQuery>())).Returns(new List<Guid>());
    }

    [Fact]
    public async Task ExecuteAsync_SpellingsOfOnePersonSharingACredit_LeavesOneRowAndOneCredit()
    {
        AddPerson("Jose");
        AddCredit("José", _personId, "Self");
        AddCredit("Jose", _personId, "Self");

        var task = new PeopleValidationTask(
            _libraryManager.Object,
            Mock.Of<ILocalizationManager>(),
            CreateDbContextFactory(),
            Mock.Of<IFileSystem>(),
            NullLogger<PeopleValidationTask>.Instance,
            NullLogger<PeopleValidator>.Instance,
            _lookup);
        await task.ExecuteAsync(new Progress<double>(), TestContext.Current.CancellationToken);

        using var ctx = CreateDbContext();
        var credit = Assert.Single(ctx.Peoples);
        var map = Assert.Single(ctx.PeopleBaseItemMap);
        Assert.Equal((credit.Id, _movieId, "Self"), (map.PeopleId, map.ItemId, map.Role));
    }

    [Fact]
    public async Task Run_UnlinkedCreditSpelledDifferently_IsLinkedToTheExistingPerson()
    {
        AddPerson("Zoe Saldana");
        AddCredit("Zoë Saldaña", Guid.Empty, "Neytiri");
        _libraryManager.Setup(l => l.GetPerson("Zoë Saldaña")).Returns(new Person { Id = _personId, Name = "Zoe Saldana" });

        await new PeopleValidator(_libraryManager.Object, NullLogger<PeopleValidator>.Instance)
            .Run(new Progress<double>(), TestContext.Current.CancellationToken);

        using var ctx = CreateDbContext();
        Assert.Equal(_personId, Assert.Single(ctx.Peoples).ItemId);
        _libraryManager.Verify(l => l.GetOrCreatePerson(It.IsAny<string>()), Times.Never);
    }

    private void AddPerson(string name)
    {
        using var ctx = CreateDbContext();
        ctx.BaseItems.Add(new BaseItemEntity
        {
            Id = _personId,
            Type = _lookup.BaseItemKindNames[BaseItemKind.Person],
            Name = name,
            CleanName = name.GetCleanValue()
        });
        ctx.SaveChanges();
    }

    private void AddCredit(string name, Guid personId, string role)
    {
        using var ctx = CreateDbContext();
        var creditId = Guid.NewGuid();
        ctx.Peoples.Add(new People
        {
            Id = creditId,
            Name = name,
            CleanName = name.GetCleanValue(),
            ItemId = personId,
            PersonType = nameof(PersonKind.Actor)
        });
        ctx.PeopleBaseItemMap.Add(new PeopleBaseItemMap { Item = null!, ItemId = _movieId, People = null!, PeopleId = creditId, Role = role });
        ctx.SaveChanges();
    }
}
