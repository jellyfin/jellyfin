using System.Collections.Generic;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Configuration;

/// <summary>
/// Registers <see cref="ScannerOptions"/> as the <c>scanner</c> named configuration.
/// </summary>
public class ScannerConfigurationFactory : IConfigurationFactory
{
    /// <inheritdoc />
    public IEnumerable<ConfigurationStore> GetConfigurations()
    {
        return
        [
            new ConfigurationStore
            {
                ConfigurationType = typeof(ScannerOptions),
                Key = ScannerConfigurationExtensions.ConfigurationKey
            }
        ];
    }
}
