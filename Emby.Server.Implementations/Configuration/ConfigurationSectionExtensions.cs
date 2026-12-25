using System;
using Microsoft.Extensions.Configuration;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Extension methods for reading options types from the configuration.
/// </summary>
public static class ConfigurationSectionExtensions
{
    /// <summary>
    /// Reads an options type, using its defaults for everything that is not configured.
    /// </summary>
    /// <typeparam name="T">The options type.</typeparam>
    /// <param name="section">The section that holds the options.</param>
    /// <returns>The options.</returns>
    public static T GetOptions<T>(this IConfigurationSection section)
        where T : class, new()
    {
        var options = new T();
        section.BindOptions(options);
        return options;
    }

    /// <summary>
    /// Binds a section to an options object. Configured arrays replace the defaults of the object,
    /// whereas <see cref="ConfigurationBinder"/> on its own would append to them.
    /// </summary>
    /// <param name="section">The section that holds the options.</param>
    /// <param name="options">The options object with its defaults.</param>
    public static void BindOptions(this IConfigurationSection section, object options)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(options);

        ClearConfiguredArrays(section, options);
        section.Bind(options);
    }

    private static void ClearConfiguredArrays(IConfigurationSection section, object options)
    {
        foreach (var property in options.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            var type = property.PropertyType;
            if (!type.IsClass || type == typeof(string))
            {
                continue;
            }

            var child = section.GetSection(property.Name);
            if (!child.Exists())
            {
                continue;
            }

            if (type.IsArray)
            {
                if (property.GetSetMethod() is not null)
                {
                    property.SetValue(options, Array.CreateInstance(type.GetElementType()!, 0));
                }
            }
            else if (property.GetValue(options) is { } nested)
            {
                ClearConfiguredArrays(child, nested);
            }
        }
    }
}
