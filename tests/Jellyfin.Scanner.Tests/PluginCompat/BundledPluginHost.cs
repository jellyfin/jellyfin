using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using Jellyfin.Scanner.Tests.Enrichment;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Providers.Plugins.Tmdb;
using MetaBrainz.MusicBrainz;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TMDbLib.Client;
using AudioDbPlugin = MediaBrowser.Providers.Plugins.AudioDb.Plugin;
using MusicBrainzPlugin = MediaBrowser.Providers.Plugins.MusicBrainz.Plugin;
using OmdbPlugin = MediaBrowser.Providers.Plugins.Omdb.Plugin;
using TmdbPlugin = MediaBrowser.Providers.Plugins.Tmdb.Plugin;

namespace Jellyfin.Scanner.Tests.PluginCompat;

/// <summary>
/// Runs Stage 3 with the plugins that come with the server, which talk to a <see cref="StubWebServer"/>.
/// </summary>
internal sealed class BundledPluginHost : IDisposable
{
    private static readonly string[] _plugins = [typeof(TmdbPlugin).Namespace!, typeof(OmdbPlugin).Namespace!, typeof(MusicBrainzPlugin).Namespace!, typeof(AudioDbPlugin).Namespace!];

    private readonly MusicBrainzPlugin _musicBrainz;

    /// <summary>
    /// Initializes a new instance of the <see cref="BundledPluginHost"/> class.
    /// </summary>
    /// <param name="providerTypes">The providers to run, or none for all of them.</param>
    public BundledPluginHost(params IReadOnlyList<Type> providerTypes)
    {
        // A plugin makes itself known through a static property, which its providers use.
        var appPaths = new Mock<IApplicationPaths>();
        appPaths.SetReturnsDefault("/server/unused");
        var serializer = new Mock<IXmlSerializer>();
        serializer.Setup(s => s.DeserializeFromFile(It.IsAny<Type>(), It.IsAny<string>())).Returns((Type type, string _) => Activator.CreateInstance(type)!);
        _ = new TmdbPlugin(appPaths.Object, serializer.Object);
        _ = new OmdbPlugin(appPaths.Object, serializer.Object);
        _ = new AudioDbPlugin(appPaths.Object, serializer.Object);
        _musicBrainz = new MusicBrainzPlugin(
            appPaths.Object,
            serializer.Object,
            Mock.Of<IApplicationHost>(h => h.Name == "Test" && h.ApplicationVersionString == "1.0" && h.ApplicationUserAgentAddress == "test.invalid"),
            NullLogger<MusicBrainzPlugin>.Instance);
        _musicBrainz.MusicBrainzQuery.ConfigureClientCreation(CreateClient);
        Query.DelayBetweenRequests = 0;

        Enrichment = new EnrichmentHost(
            providerTypes: providerTypes.Count == 0 ? ProviderTypes : providerTypes,
            configure: services =>
            {
                var clients = new Mock<IHttpClientFactory>();
                clients.Setup(c => c.CreateClient(It.IsAny<string>())).Returns(CreateClient);
                services.AddSingleton(clients.Object);
                services.AddSingleton(_ => CreateTmdbClientManager());
            });

        // Some of the providers are off by default.
        Enrichment.Configuration.MetadataOptions = [];
    }

    /// <summary>
    /// Gets all metadata and image providers of the bundled plugins.
    /// </summary>
    public static IReadOnlyList<Type> ProviderTypes { get; } = typeof(TmdbPlugin).Assembly.GetExportedTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && Array.Exists(_plugins, p => t.Namespace!.StartsWith(p, StringComparison.Ordinal)))
        .Where(t => t.IsAssignableTo(typeof(IMetadataProvider)) || t.IsAssignableTo(typeof(IImageProvider)))
        .OrderBy(t => t.FullName, StringComparer.Ordinal)
        .ToList();

    public EnrichmentHost Enrichment { get; }

    public StubWebServer Server { get; } = OnlineResponses.CreateServer();

    /// <summary>
    /// Creates an item that all bundled providers for its type can find.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The item, as Stage 2.5 would return it.</returns>
    public IdentifiedItem CreateItem(Type type)
        => type.Name switch
        {
            nameof(Movie) => Create<Movie>("Inception/Inception.mkv", (MetadataProvider.Tmdb, "27205"), (MetadataProvider.Imdb, "tt1375666")),
            nameof(Trailer) => Create<Trailer>("Inception/trailers/Inception.mkv", (MetadataProvider.Tmdb, "27205"), (MetadataProvider.Imdb, "tt1375666")),
            nameof(Series) => EnrichmentHost.Identify(CreateSeries()),
            nameof(Season) => CreateSeason(CreateSeries()),
            nameof(Episode) => CreateEpisode(CreateSeries()),
            nameof(Person) => Create<Person>("people/Leonardo DiCaprio", (MetadataProvider.Tmdb, "6193")),
            nameof(BoxSet) => Create<BoxSet>("The Dark Knight", (MetadataProvider.Tmdb, "263")),
            nameof(MusicArtist) => Create<MusicArtist>("Radiohead", (MetadataProvider.MusicBrainzArtist, OnlineResponses.ArtistId)),
            nameof(MusicAlbum) => Create<MusicAlbum>(
                "Radiohead/OK Computer",
                (MetadataProvider.MusicBrainzAlbum, OnlineResponses.ReleaseId),
                (MetadataProvider.MusicBrainzReleaseGroup, OnlineResponses.ReleaseGroupId)),
            _ => throw new NotSupportedException(type.Name)
        };

    public void Dispose()
    {
        Enrichment.Dispose();
        _musicBrainz.Dispose();
        Server.Dispose();
    }

    private HttpClient CreateClient() => new(Server, disposeHandler: false);

    private TmdbClientManager CreateTmdbClientManager()
    {
        // The manager creates its client itself, and the client has a constructor for tests that is not public.
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var client = (TMDbClient)Activator.CreateInstance(typeof(TMDbClient), Flags, null, ["key", true, "api.themoviedb.org", null, null, Server], null)!;
        client.ThrowApiExceptions = false;

        var manager = new TmdbClientManager();
        var field = typeof(TmdbClientManager).GetField("_tmDbClient", Flags)!;
        ((TMDbClient)field.GetValue(manager)!).Dispose();
        field.SetValue(manager, client);
        return manager;
    }

    private IdentifiedItem Create<T>(string path, params (MetadataProvider Provider, string Id)[] ids)
        where T : BaseItem, new()
        => EnrichmentHost.Identify(Enrichment.CreateItem<T>(path, i => Array.ForEach(ids, id => i.SetProviderId(id.Provider, id.Id))));

    private Series CreateSeries()
        => Enrichment.CreateItem<Series>(
            "Breaking Bad",
            s =>
            {
                s.SetProviderId(MetadataProvider.Tmdb, "1396");
                s.SetProviderId(MetadataProvider.Imdb, "tt0903747");
            });

    private IdentifiedItem CreateSeason(Series series)
        => EnrichmentHost.Identify(Enrichment.CreateItem<Season>("Breaking Bad/Season 1", s => s.IndexNumber = 1), FileChangeKind.New, series);

    private IdentifiedItem CreateEpisode(Series series)
    {
        var episode = Enrichment.CreateItem<Episode>(
            "Breaking Bad/Season 1/Breaking Bad S01E02.mkv",
            e =>
            {
                e.IndexNumber = 2;
                e.ParentIndexNumber = 1;
                e.SetProviderId(MetadataProvider.Imdb, "tt1054724");
            });
        return EnrichmentHost.Identify(episode, FileChangeKind.New, CreateSeason(series).Item, series);
    }
}
