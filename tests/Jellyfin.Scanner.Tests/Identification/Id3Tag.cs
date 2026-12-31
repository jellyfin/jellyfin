using System;
using System.IO;
using System.Text;

namespace Jellyfin.Scanner.Tests.Identification;

/// <summary>
/// Builds the content of an MP3 file that has tags and one silent frame.
/// </summary>
internal static class Id3Tag
{
    public static byte[] Create(params (string Frame, string Value)[] frames)
    {
        using var body = new MemoryStream();
        foreach (var (frame, value) in frames)
        {
            // "TXXX:NAME" is a user defined field.
            var text = frame.StartsWith("TXXX:", StringComparison.Ordinal) ? frame[5..] + '\0' + value : value;
            byte[] data = [3, .. Encoding.UTF8.GetBytes(text)];
            body.Write(Encoding.ASCII.GetBytes(frame[..4]));
            body.Write(ToSynchsafe(data.Length));
            body.Write([0, 0]);
            body.Write(data);
        }

        var silence = new byte[417 * 4];
        for (var i = 0; i < silence.Length; i += 417)
        {
            new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(silence, i);
        }

        return [.. "ID3"u8, 4, 0, 0, .. ToSynchsafe((int)body.Length), .. body.ToArray(), .. silence];
    }

    private static byte[] ToSynchsafe(int value)
        => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];
}
