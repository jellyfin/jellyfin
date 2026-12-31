using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager;

/// <summary>
/// The merger gets providers and an item, and nothing that could read or write the database.
/// </summary>
public class MetadataMergerTests
{
    private readonly List<string> _calls = [];
    private readonly MetadataMerger<Movie, MovieInfo> _merger = new(NullLogger.Instance, new Mock<IProviderManager>(MockBehavior.Strict).Object);

    [Theory]
    [InlineData(MetadataRefreshMode.Default, true, false, false, "local,remote,remote2,custom")] // Never refreshed before.
    [InlineData(MetadataRefreshMode.Default, false, true, false, "local,remote,remote2,custom")] // Due for a refresh.
    [InlineData(MetadataRefreshMode.Default, false, false, true, "local,remote,remote2,custom")] // Replacing everything.
    [InlineData(MetadataRefreshMode.FullRefresh, false, false, false, "local,remote,remote2,custom")]
    [InlineData(MetadataRefreshMode.ValidationOnly, true, true, false, "")]
    [InlineData(MetadataRefreshMode.Default, false, false, false, "")]
    public void SelectProviders_NothingChanged_AllOrNone(MetadataRefreshMode mode, bool isFirstRefresh, bool requiresRefresh, bool replaceAll, string expected)
    {
        var options = CreateOptions(mode);
        options.ReplaceAllMetadata = replaceAll;

        Assert.Equal(expected, Select(options, isFirstRefresh, requiresRefresh));
    }

    [Theory]
    [InlineData(MetadataRefreshMode.Default, "local", "local")]
    [InlineData(MetadataRefreshMode.Default, "remote", "local,remote,remote2,custom")] // All of them, so that their order counts.
    [InlineData(MetadataRefreshMode.Default, "custom", "custom")]
    [InlineData(MetadataRefreshMode.ValidationOnly, "local", "local")]
    [InlineData(MetadataRefreshMode.ValidationOnly, "remote", "local,custom")]
    public void SelectProviders_OneChanged_ThatAndWhatDependsOnIt(MetadataRefreshMode mode, string changed, string expected)
        => Assert.Equal(expected, Select(CreateOptions(mode), false, false, changed));

    [Fact]
    public void SelectProviders_HasChangedFails_CountsAsUnchanged()
    {
        var provider = new Mock<ILocalMetadataProvider<Movie>>();
        provider.As<IHasItemChangeMonitor>().Setup(m => m.HasChanged(It.IsAny<BaseItem>(), It.IsAny<IDirectoryService>())).Throws<FormatException>();

        Assert.Empty(_merger.SelectProviders(new Movie(), [provider.Object], CreateOptions(MetadataRefreshMode.Default), false, false));
    }

    [Fact]
    public async Task RunProviders_Order_LocalUntilOneKnowsItThenRemoteThenCustom()
    {
        await RunAsync(
            new Movie(),
            CreateCustom("after"),
            CreateRemote("remote", new Movie { Tagline = "remote" }),
            CreateLocal("empty", null),
            CreateLocal("local", new Movie { Tagline = "local" }),
            CreateLocal("not asked", new Movie { Tagline = "other" }),
            CreateCustom("before", isPreRefresh: true),
            CreateRemote("remote2", new Movie { Tagline = "remote2" }));

        Assert.Equal(["before", "empty", "local", "remote", "remote2", "after"], _calls);
    }

    [Fact]
    public async Task RunProviders_SeveralKnowTheItem_FirstValueWins()
    {
        var item = new Movie { Overview = "old", Tagline = "old", HomePageUrl = "old", CustomRating = "old" };

        var result = await RunAsync(
            item,
            CreateLocal("local", new Movie { Overview = "local" }),
            CreateRemote("remote", new Movie { Overview = "remote", Tagline = "remote" }),
            CreateRemote("remote2", new Movie { Overview = "remote2", Tagline = "remote2", HomePageUrl = "remote2" }));

        Assert.Equal(("local", "remote", "remote2", "old"), (item.Overview, item.Tagline, item.HomePageUrl, item.CustomRating));
        Assert.Equal(ItemUpdateType.None | ItemUpdateType.MetadataImport | ItemUpdateType.MetadataDownload, result.UpdateType);
        Assert.Equal(0, result.Failures);
    }

    [Fact]
    public async Task RunProviders_IdFound_NextProviderReceivesIt()
    {
        var found = new Movie();
        found.SetProviderId(MetadataProvider.Imdb, "tt1375666");
        string? received = null;
        var second = CreateRemote("second", null, info => received = info.GetProviderId(MetadataProvider.Imdb));

        await RunAsync(new Movie(), CreateRemote("first", found), second);

        Assert.Equal("tt1375666", received);
    }

    [Fact]
    public async Task RunProviders_ItemLocked_OnlyPreRefreshProviders()
    {
        var item = new Movie { IsLocked = true, Overview = "old" };

        await RunAsync(item, CreateCustom("before", isPreRefresh: true), CreateLocal("local", new Movie { Overview = "new" }), CreateRemote("remote", new Movie { Overview = "new" }), CreateCustom("after"));

        Assert.Equal(["before"], _calls);
        Assert.Equal("old", item.Overview);
    }

    [Fact]
    public async Task RunProviders_LocalMetadataLocked_RemoteIsNotAsked()
    {
        var item = new Movie();

        await RunAsync(item, CreateLocal("local", new Movie { IsLocked = true, Overview = "local" }), CreateRemote("remote", new Movie()));

        Assert.Equal(["local"], _calls);
        Assert.True(item.IsLocked);
        Assert.Equal("local", item.Overview);
    }

    [Fact]
    public async Task RunProviders_FieldLocked_KeepsIt()
    {
        var item = new Movie { Name = "old", Overview = "old", LockedFields = [MetadataField.Overview] };

        await RunAsync(item, CreateRemote("remote", new Movie { Name = "new", Overview = "new" }));

        Assert.Equal(("new", "old"), (item.Name, item.Overview));
    }

    [Fact]
    public async Task RunProviders_NobodyKnowsTheItem_Unchanged()
    {
        var item = new Movie { Overview = "old" };

        var result = await RunAsync(item, CreateLocal("local", null), CreateRemote("remote", null));

        Assert.Equal(ItemUpdateType.None, result.UpdateType);
        Assert.Equal("old", item.Overview);
    }

    [Fact]
    public async Task RunProviders_OneFails_OthersRun()
    {
        var item = new Movie();

        var result = await RunAsync(item, CreateRemote("failing", null, _ => throw new FormatException("broken")), CreateRemote("remote", new Movie { Overview = "new" }), CreateCustom("after"));

        Assert.Equal((1, "broken", "new"), (result.Failures, result.ErrorMessage, item.Overview));
        Assert.Equal(["failing", "remote", "after"], _calls);
    }

    [Fact]
    public async Task RunProviders_Cancelled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        var cancelled = CreateRemote("cancelled", null, _ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException();
        });

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => RunCancellableAsync(_merger, new Movie(), [cancelled, CreateRemote("remote", new Movie())], cancellation.Token));

        Assert.Equal(["cancelled"], _calls);
    }

    // A web request that takes too long throws the same exception.
    [Fact]
    public async Task RunProviders_Timeout_IsAFailureOfTheProvider()
    {
        var item = new Movie();

        var result = await RunAsync(item, CreateRemote("slow", null, _ => throw new TaskCanceledException()), CreateRemote("remote", new Movie { Overview = "new" }));

        Assert.Equal((1, "new"), (result.Failures, item.Overview));
        Assert.Equal(["slow", "remote"], _calls);
    }

    [Fact]
    public async Task RunProviders_MergeDataOverridden_UsesIt()
    {
        var merger = new UpperCaseMerger();
        var item = new Movie();

        await RunAsync(merger, item, CreateRemote("remote", new Movie { Overview = "new" }));

        Assert.Equal("NEW", item.Overview);
    }

    private static MetadataRefreshOptions CreateOptions(MetadataRefreshMode mode) => new(Mock.Of<IDirectoryService>()) { MetadataRefreshMode = mode };

    private Task<RefreshResult> RunAsync(Movie item, params IMetadataProvider[] providers) => RunAsync(_merger, item, providers);

    private static Task<RefreshResult> RunAsync(MetadataMerger<Movie, MovieInfo> merger, Movie item, params IMetadataProvider[] providers)
        => RunCancellableAsync(merger, item, providers, TestContext.Current.CancellationToken);

    private static Task<RefreshResult> RunCancellableAsync(MetadataMerger<Movie, MovieInfo> merger, Movie item, IMetadataProvider[] providers, CancellationToken cancellationToken)
        => merger.RunProvidersAsync(
            new MetadataResult<Movie> { Item = item },
            new MovieInfo(),
            CreateOptions(MetadataRefreshMode.Default),
            providers,
            new ItemImageProvider(NullLogger.Instance, Mock.Of<IProviderManager>(), Mock.Of<IFileSystem>()),
            isSavingMetadata: false,
            cancellationToken);

    private string Select(MetadataRefreshOptions options, bool isFirstRefresh, bool requiresRefresh, string? changed = null)
    {
        IMetadataProvider[] providers =
        [
            CreateLocal("local", null, changed == "local"),
            CreateRemote("remote", null, null, changed == "remote"),
            CreateRemote("remote2", null),
            CreateCustom("custom", isPreRefresh: false, changed == "custom")
        ];
        return string.Join(',', _merger.SelectProviders(new Movie(), providers, options, isFirstRefresh, requiresRefresh).Select(p => p.Name));
    }

    private ILocalMetadataProvider<Movie> CreateLocal(string name, Movie? found, bool hasChanged = false)
    {
        var provider = Create<ILocalMetadataProvider<Movie>>(name, hasChanged);
        provider.Setup(p => p.GetMetadata(It.IsAny<ItemInfo>(), It.IsAny<IDirectoryService>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add(name))
            .ReturnsAsync(CreateResult(found));
        return provider.Object;
    }

    private IRemoteMetadataProvider<Movie, MovieInfo> CreateRemote(string name, Movie? found, Action<MovieInfo>? onCall = null, bool hasChanged = false)
    {
        var provider = Create<IRemoteMetadataProvider<Movie, MovieInfo>>(name, hasChanged);
        provider.Setup(p => p.GetMetadata(It.IsAny<MovieInfo>(), It.IsAny<CancellationToken>()))
            .Returns((MovieInfo info, CancellationToken _) =>
            {
                _calls.Add(name);
                onCall?.Invoke(info);
                return Task.FromResult(CreateResult(found));
            });
        return provider.Object;
    }

    private ICustomMetadataProvider<Movie> CreateCustom(string name, bool isPreRefresh = false, bool hasChanged = false)
    {
        var provider = Create<ICustomMetadataProvider<Movie>>(name, hasChanged);
        provider.Setup(p => p.FetchAsync(It.IsAny<Movie>(), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add(name))
            .ReturnsAsync(ItemUpdateType.None);
        if (isPreRefresh)
        {
            provider.As<IPreRefreshProvider>();
        }

        return provider.Object;
    }

    private static Mock<T> Create<T>(string name, bool hasChanged)
        where T : class, IMetadataProvider
    {
        var provider = new Mock<T>();
        provider.Setup(p => p.Name).Returns(name);
        provider.As<IHasItemChangeMonitor>().Setup(m => m.HasChanged(It.IsAny<BaseItem>(), It.IsAny<IDirectoryService>())).Returns(hasChanged);
        return provider;
    }

    private static MetadataResult<Movie> CreateResult(Movie? found) => new() { HasMetadata = found is not null, Item = found! };

    private sealed class UpperCaseMerger() : MetadataMerger<Movie, MovieInfo>(NullLogger.Instance, Mock.Of<IProviderManager>())
    {
        protected override void MergeData(MetadataResult<Movie> source, MetadataResult<Movie> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
        {
            base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);
            target.Item.Overview = target.Item.Overview?.ToUpperInvariant();
        }
    }
}
