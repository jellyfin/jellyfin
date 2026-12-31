using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// An enriched item always has all of its people, and they are the ones that the library knows.
/// </summary>
[Collection(ServerHostTests.Name)]
public sealed class PeopleTests : IDisposable
{
    private readonly Dictionary<string, List<PersonInfo>> _found = [];
    private readonly EnrichmentHost _host;

    public PeopleTests()
    {
        var provider = new FakeLocalProvider<Movie>("Nfo", info => _found.GetValueOrDefault(info.Path) is { } people
            ? new MetadataResult<Movie> { HasMetadata = true, Item = new Movie(), People = people }
            : null);
        _host = new EnrichmentHost([provider]);
    }

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData(FileChangeKind.New, 0)]
    [InlineData(FileChangeKind.Unchanged, 1)]
    public async Task NobodyFound_StoredPeople(FileChangeKind change, int expected)
    {
        var movie = _host.CreateItem<Movie>("A.mkv");
        _host.Library.People[movie.Id] = [new PersonInfo { Name = "Stored", Type = PersonKind.Actor }];

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(movie, change));

        Assert.Equal(expected, result.People.Count(p => p.Name == "Stored"));
        Assert.Equal(expected, result.People.Count);
    }

    [Fact]
    public async Task ItemWithoutPeople_Nobody()
    {
        var folder = _host.CreateItem<Folder>("Folder");
        _host.Library.People[folder.Id] = [new PersonInfo { Name = "Stored", Type = PersonKind.Actor }];

        Assert.Empty((await _host.EnrichAsync(EnrichmentHost.Identify(folder, FileChangeKind.Unchanged))).People);
    }

    [Fact]
    public async Task SameName_IsKnownPerson()
    {
        AddKnown("Robert Downey Jr.", ("Tmdb", "3223"), ("Imdb", "nm0000375"));

        var person = Assert.Single(await EnrichAsync("A.mkv", Create("robert downey jr. ", "Tony", ("Imdb", "nm1"), ("Tvdb", "5"))));

        Assert.Equal(("Robert Downey Jr.", "Tony", PersonKind.Actor), (person.Name, person.Role, person.Type));

        // What was found is newer.
        Assert.Equal([("Imdb", "nm1"), ("Tmdb", "3223"), ("Tvdb", "5")], person.ProviderIds.Select(i => (i.Key, i.Value)).Order());
    }

    [Fact]
    public async Task SameProviderId_IsKnownPerson()
    {
        AddKnown("Robert Downey Jr.", ("Tmdb", "3223"));
        AddKnown("Somebody", ("Tmdb", "1"));

        Assert.Equal(["Robert Downey Jr.", "New"], await GetNamesAsync("A.mkv", Create("Robert Downey Junior", "Tony", ("Tmdb", "3223")), Create("New", "X", ("Tmdb", "2"))));
    }

    /// <summary>
    /// A name that the library has is never replaced, whatever its provider ID says.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NameAndProviderIdOfDifferentPeople_NameDecides()
    {
        AddKnown("A", ("Tmdb", "1"));
        AddKnown("B");

        Assert.Equal(["B"], await GetNamesAsync("A.mkv", Create("B", "X", ("Tmdb", "1"))));
    }

    [Fact]
    public async Task TwoSpellingsOfOnePerson_OneCredit()
    {
        AddKnown("Robert Downey Jr.", ("Tmdb", "3223"));

        Assert.Equal(["Robert Downey Jr."], await GetNamesAsync("A.mkv", Create("Robert Downey Jr.", "Tony"), Create("R. Downey", "Tony", ("Tmdb", "3223"))));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("")]
    public async Task MeaninglessProviderId_IsIgnored(string id)
        => Assert.Equal(["A", "B"], await GetNamesAsync("A.mkv", Create("A", "X", ("Tvdb", id)), Create("B", "Y", ("Tvdb", id))));

    [Fact]
    public async Task FoundEarlierInScan_IsKnownPerson()
    {
        var context = _host.CreateContext();
        _found[EnrichmentHost.GetPath("A.mkv")] = [Create("Robert Downey Jr.", "Tony", ("Tmdb", "3223"))];
        _found[EnrichmentHost.GetPath("B.mkv")] = [Create("Robert Downey Junior", "Sherlock", ("Tmdb", "3223")), Create("ROBERT DOWNEY JR.", "Self")];

        await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("A.mkv")), context: context);
        _host.Library.Mock.Invocations.Clear();
        _host.Library.Queries.Clear();
        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("B.mkv")), context: context);

        Assert.Equal(["Robert Downey Jr. | Actor | Sherlock", "Robert Downey Jr. | Actor | Self"], SampleMetadata.Describe(result.People));

        // Only the name that did not come up before is looked up, and its ID is known.
        Assert.Equal(["Robert Downey Junior"], _host.Library.Mock.Invocations.Where(i => i.Method.Name == "GetPersonId").Select(i => i.Arguments[0]));
        Assert.Single(_host.Library.Queries);
    }

    /// <summary>
    /// Providers can keep what they return, and return it again for the next item.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task KnownPerson_FoundOneIsNotChanged()
    {
        AddKnown("Name", ("Tmdb", "1"));
        var person = Create("name", "X");

        await EnrichAsync("A.mkv", person);

        Assert.Equal("name", person.Name);
        Assert.Empty(person.ProviderIds);
    }

    private static PersonInfo Create(string name, string role, params (string Provider, string Id)[] ids)
        => new() { Name = name, Role = role, Type = PersonKind.Actor, ProviderIds = ids.ToDictionary(i => i.Provider, i => i.Id) };

    private void AddKnown(string name, params (string Provider, string Id)[] ids)
        => _host.Library.Items.Add(new Person { Id = Guid.NewGuid(), Name = name, ProviderIds = ids.ToDictionary(i => i.Provider, i => i.Id) });

    private async Task<IReadOnlyList<PersonInfo>> EnrichAsync(string path, params PersonInfo[] people)
    {
        _found[EnrichmentHost.GetPath(path)] = [.. people];
        return (await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>(path)))).People;
    }

    private async Task<IEnumerable<string>> GetNamesAsync(string path, params PersonInfo[] people) => (await EnrichAsync(path, people)).Select(p => p.Name);
}
