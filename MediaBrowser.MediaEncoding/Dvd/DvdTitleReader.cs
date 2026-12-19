using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Splits a DVD title into parts with continuous timestamps.
/// </summary>
/// <remarks>
/// A title is one stream cut into files of at most 1 GiB. The timestamps restart at each VOB ID in that stream,
/// which is unrelated to where the files are cut, so probing the files yields wrong durations.
/// </remarks>
internal static class DvdTitleReader
{
    private const int SectorSize = 2048;
    private const int CellAddressTablePointer = 0xE0;
    private const int CellAddressHeaderSize = 8;
    private const int CellAddressSize = 12;

    private static ReadOnlySpan<byte> Magic => "DVDVIDEO-VTS"u8;

    /// <summary>
    /// Gets the path of the title a VOB file belongs to, e.g. /dvd/VTS_01 for /dvd/VTS_01_2.VOB.
    /// </summary>
    /// <param name="vobPath">The path to the VOB file.</param>
    /// <returns>The path without part number and extension.</returns>
    internal static string GetTitlePath(string vobPath)
    {
        var path = Path.ChangeExtension(vobPath, null);
        var separator = path.LastIndexOf('_');
        return separator > path.LastIndexOf(Path.DirectorySeparatorChar) ? path[..separator] : path;
    }

    /// <summary>
    /// Reads the byte ranges of the VOB IDs of a title from its IFO file.
    /// </summary>
    /// <param name="ifo">The content of the IFO file.</param>
    /// <returns>The ranges relative to the start of the title, or an empty list if they can't be determined.</returns>
    internal static IReadOnlyList<(long Start, long End)> ReadVobRanges(ReadOnlySpan<byte> ifo)
    {
        if (ifo.Length < CellAddressTablePointer + sizeof(uint) || !ifo.StartsWith(Magic))
        {
            return [];
        }

        var tableStart = BinaryPrimitives.ReadUInt32BigEndian(ifo[CellAddressTablePointer..]) * (long)SectorSize;
        if (tableStart == 0 || tableStart + CellAddressHeaderSize > ifo.Length)
        {
            return [];
        }

        var table = ifo[(int)tableStart..];
        var tableSize = BinaryPrimitives.ReadUInt32BigEndian(table[4..]) + 1L;
        if (tableSize < CellAddressHeaderSize || tableSize > table.Length)
        {
            return [];
        }

        var cells = new List<(int VobId, uint Start, uint End)>();
        for (var offset = CellAddressHeaderSize; offset + CellAddressSize <= tableSize; offset += CellAddressSize)
        {
            var cell = table.Slice(offset, CellAddressSize);
            cells.Add((
                BinaryPrimitives.ReadUInt16BigEndian(cell),
                BinaryPrimitives.ReadUInt32BigEndian(cell[4..]),
                BinaryPrimitives.ReadUInt32BigEndian(cell[8..])));
        }

        var ranges = new List<(long Start, long End)>();
        var seen = new HashSet<int>();
        var lastVobId = -1;
        foreach (var (vobId, start, end) in cells.OrderBy(c => c.Start))
        {
            var range = (Start: start * (long)SectorSize, End: (end + 1L) * SectorSize);
            if (range.End <= range.Start || (ranges.Count > 0 && range.Start < ranges[^1].End))
            {
                return [];
            }

            if (vobId == lastVobId)
            {
                ranges[^1] = (ranges[^1].Start, range.End);
                continue;
            }

            // Interleaved VOBs (multiple angles) are not continuous
            if (!seen.Add(vobId))
            {
                return [];
            }

            ranges.Add(range);
            lastVobId = vobId;
        }

        return ranges;
    }

    /// <summary>
    /// Gets the FFmpeg inputs for the ranges of a title.
    /// </summary>
    /// <param name="files">The files of the title in playback order.</param>
    /// <param name="ranges">The ranges to play.</param>
    /// <returns>One FFmpeg input for each range.</returns>
    internal static IReadOnlyList<string> GetInputs(IReadOnlyList<(string Path, long Length)> files, IReadOnlyList<(long Start, long End)> ranges)
    {
        var inputs = new List<string>();
        foreach (var (start, end) in ranges)
        {
            var parts = new List<string>();
            var fileStart = 0L;
            foreach (var (path, length) in files)
            {
                var partStart = Math.Max(start - fileStart, 0);
                var partEnd = Math.Min(end - fileStart, length);
                if (partStart < partEnd)
                {
                    parts.Add(partStart == 0 && partEnd == length
                        ? path
                        : string.Create(CultureInfo.InvariantCulture, $"subfile,,start,{partStart},end,{partEnd},,:{path}"));
                }

                fileStart += length;
            }

            if (parts.Count > 0)
            {
                inputs.Add(parts.Count == 1 && !parts[0].StartsWith("subfile,", StringComparison.Ordinal)
                    ? parts[0]
                    : "concat:" + string.Join('|', parts));
            }
        }

        return inputs;
    }
}
