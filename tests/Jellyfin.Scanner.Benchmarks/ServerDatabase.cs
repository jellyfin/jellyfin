using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Reads what a server has stored, to check that both did the same work.
/// </summary>
public static class ServerDatabase
{
    private static readonly string[] _tables =
    [
        "AncestorIds", "BaseItemImageInfos", "BaseItemProviders", "Chapters", "ItemValues", "ItemValuesMap", "MediaStreamInfos", "PeopleBaseItemMap", "Peoples"
    ];

    /// <summary>
    /// Counts the items by type and the rows of the tables around them.
    /// </summary>
    /// <param name="dataPath">The folder of the server.</param>
    /// <returns>The counts and the size of the database.</returns>
    public static Dictionary<string, object> Read(string dataPath)
    {
        var path = Path.Combine(dataPath, "data", "jellyfin.db");
        var values = new Dictionary<string, object>
        {
            ["dbSizeBytes"] = new[] { path, path + "-wal" }.Where(File.Exists).Sum(f => new FileInfo(f).Length)
        };

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        foreach (var (name, count) in Query(connection, "SELECT Type, COUNT(*) FROM BaseItems GROUP BY Type"))
        {
            values["items." + name[(name.LastIndexOf('.') + 1)..]] = count;
        }

        foreach (var (name, _) in Query(connection, "SELECT name, 0 FROM sqlite_master WHERE type = 'table'").Where(t => _tables.Contains(t.Name)).ToList())
        {
            values["rows." + name] = Query(connection, $"SELECT '', COUNT(*) FROM \"{name}\"").Single().Count;
        }

        foreach (var (name, value) in new[]
        {
            ("check.withPlot", "Overview IS NOT NULL AND Overview <> ''"),
            ("check.edited", "Tagline = 'Edited'"),
            ("check.withParent", "ParentId IS NOT NULL"),
            ("check.seriesWithoutLibrary", "Type LIKE '%.Series' AND NOT EXISTS (SELECT 1 FROM AncestorIds a WHERE a.ItemId = BaseItems.Id)")
        })
        {
            values[name] = Query(connection, "SELECT '', COUNT(*) FROM BaseItems WHERE " + value).Single().Count;
        }

        return values;
    }

    private static IEnumerable<(string Name, long Count)> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // All parts are constants, or names of tables from the list above.
        command.CommandText = sql;
#pragma warning restore CA2100
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            yield return (Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!, reader.GetInt64(1));
        }
    }
}
