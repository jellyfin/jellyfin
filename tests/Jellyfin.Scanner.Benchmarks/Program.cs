using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Runs the benchmark.
/// </summary>
/// <remarks>
/// <para>Usage: <c>--work=folder --ffmpeg=path [--sizes=10000,50000,100000] [--repetitions=3] [--idle=30] [--trace] [--keep] [--layout=grouped]</c>.</para>
/// <para>The work folder needs the two published servers (<c>pub-old</c>, <c>pub-new</c>) and the plugin for each (<c>plugin-old</c>, <c>plugin-new</c>).
/// Results that are already there are not measured again. With <c>--keep</c>, the databases and the last server are kept as well.
/// With <c>--layout=grouped</c>, movies and artists lie in plain folders that group them, and each change adds such a folder.</para>
/// </remarks>
public static class Program
{
    private static readonly string[] _scenarios = ["full", "unchanged", "changed"];
    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// The entry point.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> Main(string[] args)
    {
        var options = args.Select(a => a.TrimStart('-').Split('=', 2)).ToDictionary(a => a[0], a => a.Length > 1 ? a[1] : "true", StringComparer.Ordinal);
        if (!options.TryGetValue("work", out var work) || !options.TryGetValue("ffmpeg", out var ffmpeg))
        {
            await Console.Error.WriteLineAsync("Usage: --work=<folder> --ffmpeg=<path> [--sizes=10000,50000,100000] [--repetitions=3] [--idle=30] [--trace] [--keep] [--layout=grouped]").ConfigureAwait(false);
            return 1;
        }

        work = Path.GetFullPath(work);
        var sizes = options.GetValueOrDefault("sizes", "10000,50000,100000").Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture));
        var repetitions = int.Parse(options.GetValueOrDefault("repetitions", "3"), CultureInfo.InvariantCulture);
        var idle = int.Parse(options.GetValueOrDefault("idle", "30"), CultureInfo.InvariantCulture);
        var isTraced = options.ContainsKey("trace");
        var isGrouped = options.GetValueOrDefault("layout") == "grouped";
        var templates = new MediaTemplates(ffmpeg);
        BenchmarkServer.CreateTools(work, ffmpeg);
        Directory.CreateDirectory(Path.Combine(work, "results"));

        foreach (var size in sizes)
        {
            for (var repetition = 1; repetition <= (isTraced ? 1 : repetitions); repetition++)
            {
                // Whatever else the machine does over time affects both alike.
                string[] servers = repetition % 2 == 1 ? ["old", "new"] : ["new", "old"];
                foreach (var server in servers)
                {
                    await MeasureAsync(work, templates, server, size, isTraced ? "trace" : repetition.ToString(CultureInfo.InvariantCulture), idle, options.ContainsKey("keep"), isGrouped).ConfigureAwait(false);
                }
            }
        }

        WriteTable(Path.Combine(work, "results"));
        return 0;
    }

    private static async Task MeasureAsync(string work, MediaTemplates templates, string server, int size, string run, int idle, bool keepsDatabases, bool isGrouped)
    {
        string GetResultPath(string scenario) => Path.Combine(work, "results", $"{size}-{run}-{server}-{scenario}.json");
        if (_scenarios.All(s => File.Exists(GetResultPath(s))))
        {
            return;
        }

        // The same paths for both servers.
        var media = Path.Combine(work, "media");
        var data = Path.Combine(work, "data");
        Delete(media);
        Delete(data);
        Directory.CreateDirectory(data);
        var generator = new LibraryGenerator(templates, media, size, isGrouped);
        generator.Create();

        var instance = new BenchmarkServer(work, server, data, media);
        await instance.SetUpAsync().ConfigureAwait(false);
        foreach (var scenario in _scenarios)
        {
            if (scenario == "changed")
            {
                generator.Change();
            }

            var files = ReadAll(media);
            await FlushAsync().ConfigureAwait(false);
            var result = await instance.ScanAsync(scenario, idle, run == "trace").ConfigureAwait(false);
            result["server"] = server;
            result["size"] = size;
            result["run"] = run;
            result["scenario"] = scenario;
            result["layout"] = isGrouped ? "grouped" : "flat";
            result["files"] = files;
            await File.WriteAllTextAsync(GetResultPath(scenario), JsonSerializer.Serialize(result, _jsonOptions)).ConfigureAwait(false);
            if (keepsDatabases)
            {
                foreach (var file in Directory.EnumerateFiles(Path.Combine(data, "data"), "jellyfin.db*"))
                {
                    File.Copy(file, Path.ChangeExtension(GetResultPath(scenario), null) + Path.GetFileName(file)["jellyfin".Length..], true);
                }
            }

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {size} {run} {server} {scenario}: {result["status"]}, {result["seconds"]} s, {result["logErrors"]} errors");
        }

        var logs = Path.Combine(work, "results", "logs", $"{size}-{run}-{server}");
        Directory.CreateDirectory(logs);
        foreach (var log in Directory.EnumerateFiles(data, "output-*.log"))
        {
            File.Copy(log, Path.Combine(logs, Path.GetFileName(log)), true);
        }

        if (!keepsDatabases)
        {
            Delete(media);
            Delete(data);
        }
    }

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    // Puts everything but the empty middle of media files into the file cache, so that no scan has to wait for the disk where the other did not.
    private static int ReadAll(string folder)
    {
        var count = 0;
        var buffer = new byte[1 << 14];
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            count++;
            using var stream = File.OpenRead(file);
            stream.ReadAtLeast(buffer, buffer.Length, false);
            stream.Seek(-Math.Min(4096, stream.Length), SeekOrigin.End);
            stream.ReadAtLeast(buffer, buffer.Length, false);
        }

        return count;
    }

    private static async Task FlushAsync()
    {
        using var sync = Process.Start("sync");
        await sync.WaitForExitAsync().ConfigureAwait(false);
    }

    private static void WriteTable(string folder)
    {
        var runs = Directory.EnumerateFiles(folder, "*.json")
            .Order(StringComparer.Ordinal)
            .Select(f => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(f))!)
            .ToList();
        string[] keys = ["size", "run", "server", "scenario"];
        var columns = keys.Concat(runs.SelectMany(r => r.Keys).Except(keys).Distinct().Order(StringComparer.Ordinal)).ToList();
        File.WriteAllLines(
            Path.Combine(folder, "all.csv"),
            runs.Select(r => string.Join(',', columns.Select(c => r.TryGetValue(c, out var value) ? value.ToString() : string.Empty))).Prepend(string.Join(',', columns)));
    }
}
