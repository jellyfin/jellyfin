using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Creates small files that are valid media.
/// </summary>
public sealed class MediaTemplates
{
    private static readonly DateTime _firstDate = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly byte[] _audio;
    private readonly byte[] _video;
    private readonly byte[] _poster;

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaTemplates"/> class.
    /// </summary>
    /// <param name="ffmpegPath">The path of ffmpeg.</param>
    public MediaTemplates(string ffmpegPath)
    {
        _audio = Create(ffmpegPath, "-f lavfi -i anullsrc=r=44100:cl=mono -t 0.2 -b:a 64k -id3v2_version 0 -write_xing 0 -f mp3");
        _video = Create(ffmpegPath, "-f lavfi -i color=s=64x36:d=0.2 -c:v libx264 -f matroska");
        _poster = Create(ffmpegPath, "-f lavfi -i testsrc2=s=200x300 -frames:v 1 -q:v 12 -f mjpeg");
    }

    /// <summary>
    /// Writes a video.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="number">A number that no other file has. It decides the size and, unless the file is new, the date.</param>
    /// <param name="isNew">Whether the file has just been changed.</param>
    public void WriteVideo(string path, int number, bool isNew = false) => Write(path, _video, [], number, isNew);

    /// <summary>
    /// Writes a music track.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="number">A number that no other file has. It decides the size and, unless the file is new, the date.</param>
    /// <param name="tags">The ID3 frames and their values.</param>
    /// <param name="isNew">Whether the file has just been changed.</param>
    public void WriteAudio(string path, int number, IEnumerable<(string Frame, string Value)> tags, bool isNew = false)
        => Write(path, _audio, CreateId3Tag(tags), number, isNew);

    /// <summary>
    /// Writes a poster.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="number">The number of the media file it is for.</param>
    public void WritePoster(string folder, int number)
    {
        var path = Path.Combine(folder, "poster.jpg");
        File.WriteAllBytes(path, _poster);
        File.SetLastWriteTimeUtc(path, GetDate(number));
    }

    /// <summary>
    /// Writes an NFO file.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="number">The number of the media file it is for.</param>
    /// <param name="content">The content.</param>
    public static void WriteNfo(string path, int number, string content)
    {
        File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n" + content);
        File.SetLastWriteTimeUtc(path, GetDate(number));
    }

    private static DateTime GetDate(int number) => _firstDate.AddMinutes(number);

    private static void Write(string path, byte[] content, byte[] tag, int number, bool isNew)
    {
        using (var stream = File.Create(path))
        {
            stream.Write(tag);
            stream.Write(content);

            // The rest is a hole that takes no space on the disk.
            stream.SetLength(8192 + number);
        }

        if (!isNew)
        {
            File.SetLastWriteTimeUtc(path, GetDate(number));
        }
    }

    private static byte[] CreateId3Tag(IEnumerable<(string Frame, string Value)> tags)
    {
        using var frames = new MemoryStream();
        foreach (var (frame, value) in tags)
        {
            var text = Encoding.Latin1.GetBytes(value);
            frames.Write(Encoding.ASCII.GetBytes(frame));
            frames.Write([0, 0, (byte)((text.Length + 1) >> 8), (byte)(text.Length + 1), 0, 0, 0]);
            frames.Write(text);
        }

        var size = (int)frames.Length;
        byte[] header = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, (byte)((size >> 21) & 127), (byte)((size >> 14) & 127), (byte)((size >> 7) & 127), (byte)(size & 127)];
        return [.. header, .. frames.ToArray()];
    }

    private static byte[] Create(string ffmpegPath, string arguments)
    {
        var path = Path.GetTempFileName();
        try
        {
            using var process = Process.Start(ffmpegPath, string.Format(CultureInfo.InvariantCulture, "-v error -y {0} \"{1}\"", arguments, path));
            process.WaitForExit();
            return process.ExitCode == 0 ? File.ReadAllBytes(path) : throw new InvalidOperationException("ffmpeg failed: " + arguments);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
