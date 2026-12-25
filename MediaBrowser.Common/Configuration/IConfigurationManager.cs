#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Common.Configuration
{
    /// <summary>
    /// The legacy access to the configuration, kept for plugins.
    /// </summary>
    /// <remarks>
    /// The events are only raised for settings that are saved with this manager, not for those that the server saves.
    /// Use <see cref="Microsoft.Extensions.Options.IOptionsMonitor{TOptions}"/> to observe every change. Its listeners run several times
    /// per save, at first with the previous values, and also when other settings were saved, so compare the values that matter.
    /// </remarks>
    [Obsolete("The configuration manager has been deprecated and will be removed in 14.0 in favour of dotnet's built-in options. Use IOptions<T> to read settings, IOptionsMonitor<T> to observe changes and IWritableOptions<T> to save them.")]
    public interface IConfigurationManager
    {
        /// <summary>
        /// Occurs before a named configuration is saved with this manager. Changes that the server saves are not reported.
        /// </summary>
        event EventHandler<ConfigurationUpdateEventArgs> NamedConfigurationUpdating;

        /// <summary>
        /// Occurs after the server configuration was saved with this manager. Changes that the server saves are not reported.
        /// </summary>
        event EventHandler<EventArgs> ConfigurationUpdated;

        /// <summary>
        /// Occurs after a named configuration was saved with this manager. Changes that the server saves are not reported.
        /// </summary>
        event EventHandler<ConfigurationUpdateEventArgs> NamedConfigurationUpdated;

        /// <summary>
        /// Gets the application paths.
        /// </summary>
        /// <value>The application paths.</value>
        IApplicationPaths CommonApplicationPaths { get; }

        /// <summary>
        /// Gets the configuration.
        /// </summary>
        /// <value>The configuration.</value>
        BaseApplicationConfiguration CommonConfiguration { get; }

        /// <summary>
        /// Saves the configuration.
        /// </summary>
        void SaveConfiguration();

        /// <summary>
        /// Replaces the configuration.
        /// </summary>
        /// <param name="newConfiguration">The new configuration.</param>
        void ReplaceConfiguration(BaseApplicationConfiguration newConfiguration);

        /// <summary>
        /// Manually pre-loads a factory so that it is available pre system initialisation.
        /// </summary>
        /// <typeparam name="T">Class to register.</typeparam>
        void RegisterConfiguration<T>()
            where T : IConfigurationFactory;

        /// <summary>
        /// Gets the configuration.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>System.Object.</returns>
        object GetConfiguration(string key);

        /// <summary>
        /// Gets the array of configuration stores.
        /// </summary>
        /// <returns>Array of ConfigurationStore.</returns>
        ConfigurationStore[] GetConfigurationStores();

        /// <summary>
        /// Gets the type of the configuration.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>Type.</returns>
        Type GetConfigurationType(string key);

        /// <summary>
        /// Saves the configuration.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="configuration">The configuration.</param>
        void SaveConfiguration(string key, object configuration);

        /// <summary>
        /// Adds the parts.
        /// </summary>
        /// <param name="factories">The factories.</param>
        void AddParts(IEnumerable<IConfigurationFactory> factories);
    }
}
