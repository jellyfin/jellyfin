using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Jellyfin.Scanner.Benchmarks.Plugin;

/// <summary>
/// Reads the counters that the system and the runtime keep about this process.
/// </summary>
internal sealed class ProcessCounter : IDisposable
{
    private readonly Timer _timer;
    private long _peakHeap;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessCounter"/> class.
    /// </summary>
    public ProcessCounter()
    {
        // Resets the peak of the resident memory.
        File.WriteAllText("/proc/self/clear_refs", "5");
        _timer = new Timer(_ => _peakHeap = Math.Max(_peakHeap, GC.GetTotalMemory(false)), null, 0, 250);
    }

    /// <summary>
    /// Gets the highest managed memory since the start, in bytes. It is sampled.
    /// </summary>
    public long PeakHeap => _peakHeap;

    /// <summary>
    /// Gets a value of <c>/proc/self/status</c> in bytes.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The value.</returns>
    public static double ReadStatus(string name) => ReadFile("/proc/self/status")[name] * 1024;

    /// <summary>
    /// Gets the counters that only grow.
    /// </summary>
    /// <returns>The counters by name.</returns>
    public static Dictionary<string, double> Read()
    {
        using var process = Process.GetCurrentProcess();
        var io = ReadFile("/proc/self/io");
        return new Dictionary<string, double>
        {
            ["cpuSeconds"] = process.TotalProcessorTime.TotalSeconds,
            ["allocatedBytes"] = GC.GetTotalAllocatedBytes(),
            ["gcGen0"] = GC.CollectionCount(0),
            ["gcGen1"] = GC.CollectionCount(1),
            ["gcGen2"] = GC.CollectionCount(2),
            ["gcPauseSeconds"] = GC.GetTotalPauseDuration().TotalSeconds,
            ["ioReadCalls"] = io["syscr"],
            ["ioWriteCalls"] = io["syscw"],
            ["ioReadBytes"] = io["rchar"],
            ["ioWrittenBytes"] = io["wchar"],
            ["ioDiskReadBytes"] = io["read_bytes"],
            ["ioDiskWrittenBytes"] = io["write_bytes"]
        };
    }

    /// <inheritdoc />
    public void Dispose() => _timer.Dispose();

    private static Dictionary<string, double> ReadFile(string path)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split([':', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var value))
            {
                values[parts[0]] = value;
            }
        }

        return values;
    }
}
