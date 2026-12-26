using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading.Tasks;

[assembly: SupportedOSPlatform("linux")]

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Starts one of the two servers for a single step.
/// </summary>
/// <param name="workPath">The work folder.</param>
/// <param name="name">Which server: <c>old</c> or <c>new</c>.</param>
/// <param name="dataPath">The folder for the data of the server.</param>
/// <param name="mediaPath">The folder of the libraries.</param>
public sealed class BenchmarkServer(string workPath, string name, string dataPath, string mediaPath)
{
    // The server only reads the output of ffprobe. A fixed one hides no difference between the scanners behind the time of ffprobe.
    private const string ProbeScript = """
        #!/bin/sh
        case "$*" in
          *.mp3*) printf x >> "$SCANNER_BENCHMARK_PROBES"; printf '%s' '{"streams":[{"index":0,"codec_name":"mp3","codec_type":"audio","sample_rate":"44100","channels":2,"channel_layout":"stereo","bit_rate":"192000","time_base":"1/14112000","disposition":{"default":1}}],"format":{"nb_streams":1,"format_name":"mp3","duration":"215.0","size":"5160000","bit_rate":"192000"}}' ;;
          *.mkv*) printf x >> "$SCANNER_BENCHMARK_PROBES"; printf '%s' '{"streams":[{"index":0,"codec_name":"h264","profile":"High","codec_type":"video","width":1920,"height":1080,"pix_fmt":"yuv420p","level":40,"avg_frame_rate":"24000/1001","r_frame_rate":"24000/1001","time_base":"1/1000","disposition":{"default":1}},{"index":1,"codec_name":"aac","codec_type":"audio","sample_rate":"48000","channels":6,"channel_layout":"5.1","time_base":"1/1000","disposition":{"default":1},"tags":{"language":"eng"}},{"index":2,"codec_name":"subrip","codec_type":"subtitle","time_base":"1/1000","disposition":{"default":0},"tags":{"language":"eng"}}],"chapters":[],"format":{"nb_streams":3,"format_name":"matroska,webm","duration":"2640.0","size":"1320000000","bit_rate":"4000000"}}' ;;
        esac
        """;

    /// <summary>
    /// Creates the folder with ffmpeg and the replacement of ffprobe.
    /// </summary>
    /// <param name="workPath">The work folder.</param>
    /// <param name="ffmpegPath">The path of the real ffmpeg.</param>
    public static void CreateTools(string workPath, string ffmpegPath)
    {
        var tools = Directory.CreateDirectory(Path.Combine(workPath, "tools")).FullName;
        var ffprobe = Path.Combine(tools, "ffprobe");
        File.WriteAllText(ffprobe, ProbeScript);
        File.SetUnixFileMode(ffprobe, (UnixFileMode)0b111_101_101);
        File.Delete(Path.Combine(tools, "ffmpeg"));
        File.CreateSymbolicLink(Path.Combine(tools, "ffmpeg"), ffmpegPath);
    }

    /// <summary>
    /// Creates the libraries in a new server.
    /// </summary>
    /// <returns>A task.</returns>
    public async Task SetUpAsync()
    {
        var plugin = Directory.CreateDirectory(Path.Combine(dataPath, "plugins", "Benchmark_1.0.0.0")).FullName;
        File.Copy(Path.Combine(workPath, "plugin-" + name, "Jellyfin.Scanner.Benchmarks.Plugin.dll"), Path.Combine(plugin, "Jellyfin.Scanner.Benchmarks.Plugin.dll"));
        await RunAsync("setup", new() { ["ACTION"] = "setup" }, TimeSpan.FromMinutes(5), null).ConfigureAwait(false);

        // If this changed while the server runs, it would start a scan right away.
        var settings = Path.Combine(dataPath, "config", "system.xml");
        var text = await File.ReadAllTextAsync(settings).ConfigureAwait(false);
        await File.WriteAllTextAsync(
            settings,
            text.Replace("<IsStartupWizardCompleted>false<", "<IsStartupWizardCompleted>true<", StringComparison.Ordinal)).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a scan.
    /// </summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="idleSeconds">How long the server is idle before it.</param>
    /// <param name="isTraced">Whether the system calls are counted, which makes everything else meaningless.</param>
    /// <returns>All values.</returns>
    public async Task<Dictionary<string, object>> ScanAsync(string scenario, int idleSeconds, bool isTraced)
    {
        var resultPath = Path.Combine(dataPath, "result.json");
        var probesPath = Path.Combine(dataPath, "probes");
        File.Delete(resultPath);
        await File.WriteAllTextAsync(probesPath, string.Empty).ConfigureAwait(false);

        SortedDictionary<string, double>? calls = null;
        var environment = new Dictionary<string, string>
        {
            ["ACTION"] = "scan",
            ["MODE"] = scenario == "full" ? "ScanAll" : "ScanChanged",
            ["IDLE"] = idleSeconds.ToString(null as IFormatProvider),
            ["RESULT"] = resultPath
        };
        var errors = await RunAsync(
            scenario,
            environment,
            TimeSpan.FromHours(4),
            isTraced ? reader => calls = SystemCallCounter.Count(reader, mediaPath, dataPath) : null).ConfigureAwait(false);

        if (!File.Exists(resultPath))
        {
            throw new InvalidOperationException($"The {name} server has no result for {scenario}. See its log in {dataPath}.");
        }

        var text = await File.ReadAllTextAsync(resultPath).ConfigureAwait(false);
        var result = JsonSerializer.Deserialize<Dictionary<string, object>>(text)!;
        result["logErrors"] = errors;
        result["ffprobeCalls"] = new FileInfo(probesPath).Length;
        foreach (var (key, value) in ServerDatabase.Read(dataPath))
        {
            result[key] = value;
        }

        foreach (var (key, value) in calls ?? [])
        {
            result[key] = value;
        }

        return result;
    }

    private async Task<int> RunAsync(string step, Dictionary<string, string> environment, TimeSpan timeout, Action<TextReader>? readTrace)
    {
        var fifo = Path.Combine(dataPath, "trace");
        string[] server =
        [
            Path.Combine(workPath, "pub-" + name, "jellyfin"), "--datadir", dataPath, "--configdir", Path.Combine(dataPath, "config"), "--cachedir", Path.Combine(dataPath, "cache"),
            "--logdir", Path.Combine(dataPath, "log"), "--nowebclient", "--ffmpeg", Path.Combine(workPath, "tools", "ffmpeg")
        ];
        string[] tracer = ["strace", "-f", "-y", "-qq", "-e", "trace=file,read,pread64,write,pwrite64,readv,writev,preadv,pwritev,getdents64,fstat,connect", "-e", "signal=none", "-s", "0", "-o", fifo];

        // Without a network, nothing can slow down one of them by asking the internet.
        var start = new ProcessStartInfo("unshare", ["-rn", "sh", "-c", "ip link set lo up; exec \"$@\"", "sh", .. readTrace is null ? server : [.. tracer, .. server]])
        {
            WorkingDirectory = "/",
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["SCANNER_BENCHMARK_MEDIA"] = mediaPath;
        start.Environment["SCANNER_BENCHMARK_PROBES"] = Path.Combine(dataPath, "probes");
        foreach (var (key, value) in environment)
        {
            start.Environment["SCANNER_BENCHMARK_" + key] = value;
        }

        Task trace = Task.CompletedTask;
        if (readTrace is not null)
        {
            File.Delete(fifo);
            using var mkfifo = Process.Start("mkfifo", [fifo]);
            await mkfifo.WaitForExitAsync().ConfigureAwait(false);
            trace = Task.Run(() =>
            {
                using var reader = new StreamReader(fifo, new FileStreamOptions { BufferSize = 1 << 20 });
                readTrace(reader);
            });
        }

        using var process = Process.Start(start)!;
        var log = new ConcurrentQueue<string>();
        void Add(string? line)
        {
            if (line is not null)
            {
                log.Enqueue(line);
            }
        }

        process.OutputDataReceived += (_, e) => Add(e.Data);
        process.ErrorDataReceived += (_, e) => Add(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync().WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        finally
        {
            await File.WriteAllLinesAsync(Path.Combine(dataPath, $"output-{step}.log"), log.ToArray()).ConfigureAwait(false);
        }

        await trace.ConfigureAwait(false);
        return log.Count(l => l.Contains("[ERR]", StringComparison.Ordinal) || l.Contains("[FTL]", StringComparison.Ordinal));
    }
}
