using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.IO;
using Jellyfin.Extensions.Json;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Scanner;

/// <summary>
/// A server with libraries that were scanned by the new scanner. The media only exists in memory.
/// </summary>
public class ScannedServer : JellyfinApplicationFactory, IAsyncLifetime
{
    private readonly InMemoryFileSystem _media = new();
    private readonly ErrorCollectingLoggerProvider _loggerProvider = new();

    /// <summary>
    /// Gets the folder that the media seems to be in. It does not exist.
    /// </summary>
    public static string MediaPath { get; } = Path.GetFullPath(Path.DirectorySeparatorChar + "jellyfin-in-memory");

    public HttpClient Client { get; private set; } = null!;

    public Guid UserId { get; private set; }

    /// <summary>
    /// Gets what was logged as an error.
    /// </summary>
    public IReadOnlyCollection<string> Errors => _loggerProvider.Errors;

    public ScanResult Result { get; private set; } = null!;

    /// <summary>
    /// Gets a value indicating whether the new scanner does the work after the first scan.
    /// </summary>
    protected virtual bool UsesNewScanner => true;

    public static string GetPath(string relativePath) => Path.GetFullPath(Path.Combine(MediaPath, relativePath));

    public async ValueTask InitializeAsync()
    {
        AddFiles(
            "Movies/Alien (1979)/Alien (1979).mkv",
            "Movies/Alien (1979)/trailers/Teaser.mkv",
            "Movies/Brazil (1985)/Brazil (1985) - 1080p.mkv",
            "Movies/Brazil (1985)/Brazil (1985) - 720p.mkv",
            "Shows/Firefly/Season 1/Firefly S01E01.mkv",
            "Shows/Firefly/Season 1/Firefly S01E02.mkv",
            "Shows/Firefly/Season 2/Firefly S02E01.mkv",
            "Shows/Farscape/Farscape S01E01.mkv",
            "Music/Band/First Album/01 - One.mp3",
            "Music/Band/First Album/02 - Two.mp3");

        Client = CreateClient();
        Client.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(Client));
        UserId = (await AuthHelper.GetUserDtoAsync(Client)).Id;

        Services.GetRequiredService<IConfigurationManager>().SaveConfiguration("scanner", new ScannerOptions { UseNewScanner = true });
        await AddLibraryAsync("Movies", CollectionTypeOptions.movies);
        await AddLibraryAsync("Shows", CollectionTypeOptions.tvshows);
        await AddLibraryAsync("Music", CollectionTypeOptions.music);
        Result = await ScanAsync(new ScanRequest());
        Services.GetRequiredService<IConfigurationManager>().SaveConfiguration("scanner", new ScannerOptions { UseNewScanner = UsesNewScanner });
    }

    public void AddFiles(params string[] relativePaths) => Array.ForEach(relativePaths, p => _media.AddFile(GetPath(p)));

    public void Remove(string relativePath) => _media.Remove(GetPath(relativePath));

    public Task<ScanResult> ScanAsync(ScanRequest request)
        => Services.GetRequiredService<ILibraryScanner>().RunAsync(
            request with { RefreshOptions = new ScanRefreshOptions { EnableRemoteProviders = false } },
            null,
            CancellationToken.None);

    /// <summary>
    /// Adds a media folder to a library.
    /// </summary>
    /// <param name="libraryName">The name of the library.</param>
    /// <param name="relativePath">The path of the folder. The server refuses media folders that do not exist, so this does not use the API.</param>
    public void AddMediaFolder(string libraryName, string relativePath)
    {
        var folder = Path.Combine(Services.GetRequiredService<IServerApplicationPaths>().DefaultUserViewsPath, libraryName);
        Services.GetRequiredService<IFileSystem>().CreateShortcut(Path.Combine(folder, Path.GetFileName(relativePath) + ".mblink"), GetPath(relativePath));
    }

    public async Task<T> GetAsync<T>(string url)
    {
        using var response = await Client.GetAsync(string.Format(CultureInfo.InvariantCulture, url, UserId));
        response.EnsureSuccessStatusCode();
        return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Options), exactMatch: false);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(_loggerProvider);
            services.AddSingleton<ManagedFileSystem>();
            services.AddSingleton(p => MediaFileSystemProxy.Create(p.GetRequiredService<ManagedFileSystem>(), _media, MediaPath));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _loggerProvider.Dispose();
    }

    private async Task AddLibraryAsync(string name, CollectionTypeOptions type)
    {
        // Without these, every type gets its metadata from the internet.
        string[] types = ["Movie", "Trailer", "Video", "Series", "Season", "Episode", "MusicArtist", "MusicAlbum", "Audio", "Person"];
        var options = new LibraryOptions
        {
            EnableRealtimeMonitor = false,
            TypeOptions = Array.ConvertAll(types, t => new TypeOptions { Type = t })
        };
        await Services.GetRequiredService<ILibraryManager>().AddVirtualFolder(name, type, options, refreshLibrary: false);
        AddMediaFolder(name, name);
    }
}
