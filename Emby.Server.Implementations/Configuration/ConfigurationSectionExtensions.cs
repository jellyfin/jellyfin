using System;
using System.Collections;
using System.Collections.Generic;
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
    /// Binds a section to an options object. Configured arrays replace the defaults, whereas <see cref="ConfigurationBinder"/>
    /// on its own appends to everything that a constructor has set, also in the objects it creates for array entries.
    /// </summary>
    /// <param name="section">The section that holds the options.</param>
    /// <param name="options">The options object with its defaults.</param>
    public static void BindOptions(this IConfigurationSection section, object options)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(options);

        section.Bind(options);
        ReplaceArrays(section, options);
    }

    private static void ReplaceArrays(IConfigurationSection section, object options)
    {
        foreach (var property in options.GetType().GetProperties())
        {
            var type = property.PropertyType;
            if (!type.IsClass || type == typeof(string) || property.GetIndexParameters().Length > 0)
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
                    property.SetValue(options, ReadArray(child, type));
                }
            }
            else if (property.GetValue(options) is { } nested)
            {
                ReplaceArrays(child, nested);
            }
        }
    }

    private static Array ReadArray(IConfigurationSection section, Type arrayType)
    {
        var entryType = arrayType.GetElementType()!;
        if (!entryType.IsClass || entryType == typeof(string))
        {
            return (Array?)section.Get(arrayType) ?? Array.CreateInstance(entryType, 0);
        }

        var entries = new List<object>();
        foreach (var child in section.GetChildren())
        {
            try
            {
                // An empty entry stands for the defaults.
                var entry = child.Get(entryType) ?? (string.IsNullOrEmpty(child.Value) ? Activator.CreateInstance(entryType) : null);
                if (entry is not null)
                {
                    ReplaceArrays(child, entry);
                    entries.Add(entry);
                }
            }
            catch (InvalidOperationException)
            {
                // The binder also leaves out array entries with invalid values.
            }
        }

        var array = Array.CreateInstance(entryType, entries.Count);
        ((ICollection)entries).CopyTo(array, 0);
        return array;
    }
}
