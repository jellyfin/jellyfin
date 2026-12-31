using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Tests.Baseline;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Describes everything a scan left in the database, so that a column nobody thought of is compared as well.
/// </summary>
/// <remarks>
/// There is one line for each value of an item, and one for each row of the other tables. IDs are replaced by what they refer to.
/// </remarks>
internal static partial class DatabaseSnapshot
{
    private const string ItemTable = "BaseItems";

    // When something happened depends on when the test runs.
    private static readonly string[] _timeColumns = ["DateLastSaved", "DateLastRefreshed"];

    public static async Task<IReadOnlySet<string>> CreateAsync(JellyfinDbContext context, FixtureLibrary library)
    {
        var items = await ReadAsync(context, ItemTable);
        var names = items.ToDictionary(r => r["Id"], r => DescribeItem(r, library), StringComparer.OrdinalIgnoreCase);
        foreach (var (table, column) in new[] { ("Peoples", "Name"), ("ItemValues", "Value") })
        {
            foreach (var row in await ReadAsync(context, table))
            {
                names.Add(row.TryGetValue("Id", out var id) ? id : row["ItemValueId"], $"{table} {row[column]}");
            }
        }

        var lines = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            foreach (var (column, value) in item.Where(c => c.Key != "Id" && !_timeColumns.Contains(c.Key) && c.Value.Length > 0))
            {
                lines.Add($"{ItemTable} | {names[item["Id"]]} | {column}: {Resolve(value)}");
            }
        }

        foreach (var table in context.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct().Where(t => t != ItemTable))
        {
            foreach (var row in await ReadAsync(context, table))
            {
                // The IDs of rows that nothing refers to and of scans are random.
                lines.Add($"{table} | " + string.Join(" | ", row.Where(c => c.Value.Length > 0 && c.Key != "CorrelationId" && (c.Key != "Id" || names.ContainsKey(c.Value))).Select(c => $"{c.Key}: {Resolve(c.Value)}")));
            }
        }

        return lines;

        string Resolve(string value)
            => TimeRegex().Replace(
                IdRegex().Replace(value, m => names.GetValueOrDefault(Guid.Parse(m.Value).ToString(), m.Value)).Replace(library.RootPath, "~", StringComparison.Ordinal),
                m => DateTime.UtcNow - DateTime.Parse(m.Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal) < TimeSpan.FromHours(1) ? "(now)" : m.Value);
    }

    private static string DescribeItem(Dictionary<string, string> item, FixtureLibrary library)
    {
        var path = item["Path"];
        var name = path.Length > 0 ? path.Replace(library.RootPath, "~", StringComparison.Ordinal) : item["Name"];
        return $"{item["Type"].Split('.')[^1]} {name}";
    }

    private static async Task<List<Dictionary<string, string>>> ReadAsync(JellyfinDbContext context, string table)
    {
        await context.Database.OpenConnectionAsync();
        var command = context.Database.GetDbConnection().CreateCommand();
        await using (command)
        {
#pragma warning disable CA2100 // The name comes from the model.
            command.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore CA2100
            var rows = new List<Dictionary<string, string>>();
            var reader = await command.ExecuteReaderAsync();
            await using (reader)
            {
                while (await reader.ReadAsync())
                {
                    rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, i => Format(reader, i), StringComparer.Ordinal));
                }
            }

            return rows;
        }
    }

    private static string Format(IDataRecord reader, int column)
        => reader.IsDBNull(column)
            ? string.Empty
            : reader.GetValue(column) is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(reader.GetValue(column), CultureInfo.InvariantCulture)!;

    [GeneratedRegex("[0-9a-fA-F]{8}-?([0-9a-fA-F]{4}-?){3}[0-9a-fA-F]{12}")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"\d{4}-\d\d-\d\d[ T]\d\d:\d\d:\d\d(\.\d+)?Z?")]
    private static partial Regex TimeRegex();
}
