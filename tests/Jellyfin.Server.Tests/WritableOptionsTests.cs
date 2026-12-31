using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using AutoFixture;
using AutoFixture.Kernel;
using Emby.Server.Implementations.Configuration;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Tests;

public sealed class WritableOptionsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-options-test-").FullName;
    private readonly ServiceProvider _services;
    private readonly IWritableOptions<ServerConfiguration> _options;

    public WritableOptionsTests()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(_directory)
            .AddJsonFile(JellyfinConfigurationConstants.SystemJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.EncodingJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.NetworkJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.BrandingJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.DatabaseJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.LiveTvJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.XbmcMetadataJsonFile, optional: true, reloadOnChange: false)
            .AddJsonFile(JellyfinConfigurationConstants.MetadataJsonFile, optional: true, reloadOnChange: false)
            .Build();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddJellyfinOptions(configuration, _directory);

        // The validators would refuse the made-up paths of these tests.
        foreach (var validator in services.Where(s => IsGeneric(s.ServiceType, typeof(IWritableOptionsValidator<>))).ToList())
        {
            services.Remove(validator);
        }

        _services = services.BuildServiceProvider();
        _options = _services.GetRequiredService<IWritableOptions<ServerConfiguration>>();
    }

    /// <summary>
    /// Gets every settings type the server registers, once with one entry in each list and once with empty lists.
    /// </summary>
    /// <returns>The settings types and the number of entries.</returns>
    public static TheoryData<Type, int> SettingsTypes()
    {
        var data = new TheoryData<Type, int>();
        var services = new ServiceCollection().AddJellyfinOptions(new ConfigurationBuilder().Build(), string.Empty);
        foreach (var type in services.Select(s => s.ServiceType).Where(t => IsGeneric(t, typeof(IWritableOptions<>))))
        {
            data.Add(type.GetGenericArguments()[0], 1);
            data.Add(type.GetGenericArguments()[0], 0);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SettingsTypes))]
    public void Update_EverySetting_IsReadBackUnchanged(Type settingsType, int entriesPerList)
    {
        typeof(WritableOptionsTests)
            .GetMethod(nameof(AssertReadBackUnchanged), BindingFlags.Instance | BindingFlags.NonPublic)!
            .MakeGenericMethod(settingsType)
            .Invoke(this, BindingFlags.DoNotWrapExceptions, null, [entriesPerList], null);
    }

    [Fact]
    public void Update_ListsInsideListEntries_AreReadBackUnchanged()
    {
        var options = _services.GetRequiredService<IWritableOptions<LiveTvOptions>>();

        options.Update(c => c.ListingProviders = [new ListingsProviderInfo { NewsCategories = ["news"], MovieCategories = [] }]);
        options.Update(_ => { });
        options.Update(_ => { });
        options.Update(_ => { });

        var provider = Assert.Single(options.Value.ListingProviders);
        Assert.Equal(["news"], provider.NewsCategories);
        Assert.Empty(provider.MovieCategories);
        Assert.Equal(new ListingsProviderInfo().KidsCategories, provider.KidsCategories);
    }

    [Fact]
    public void Update_WithoutChanges_DoesNotGrowLists()
    {
        var defaults = new ServerConfiguration();

        _options.Update(_ => { });
        _options.Update(_ => { });

        Assert.Equal(defaults.SortRemoveWords, _options.Value.SortRemoveWords);
        Assert.Equal(defaults.MetadataOptions.Length, _options.Value.MetadataOptions.Length);
        Assert.Equal(defaults.TrickplayOptions.WidthResolutions, _options.Value.TrickplayOptions.WidthResolutions);
    }

    [Theory]
    [InlineData("https://example.org")]
    [InlineData]
    public void Update_DefaultRemovedFromList_StaysRemoved(params string[] corsHosts)
    {
        _options.Update(c => c.CorsHosts = corsHosts);

        Assert.Equal(corsHosts, _options.Value.CorsHosts);
    }

    [Fact]
    public void Update_IOptionsAlreadyRead_ReturnsNewValue()
    {
        var options = _services.GetRequiredService<IOptions<ServerConfiguration>>();
        Assert.True(options.Value.QuickConnectAvailable);

        _options.Update(c => c.QuickConnectAvailable = false);

        Assert.False(options.Value.QuickConnectAvailable);
    }

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_directory, true);
    }

    private static bool IsGeneric(Type type, Type definition)
        => type.IsGenericType && type.GetGenericTypeDefinition() == definition;

    private void AssertReadBackUnchanged<T>(int entriesPerList)
        where T : class, new()
    {
        var options = _services.GetRequiredService<IWritableOptions<T>>();
        var expected = (T)new SpecimenContext(new Fixture { RepeatCount = entriesPerList }).Resolve(typeof(T));

        options.Update(current =>
        {
            foreach (var property in typeof(T).GetProperties().Where(p => p.CanWrite))
            {
                property.SetValue(current, property.GetValue(expected));
            }
        });
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(options.Value));

        options.Update(_ => { });
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(options.Value));
    }
}
