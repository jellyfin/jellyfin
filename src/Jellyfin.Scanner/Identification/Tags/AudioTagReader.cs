using System;
using System.Collections.Generic;
using System.Linq;
using ATL;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identification.Tags;

/// <summary>
/// Reads the tags of audio files that tell what they are: title, artists, album, year, track and disc number.
/// </summary>
/// <remarks>
/// This only reads the tag block at the start or end of the file. Everything that needs the media probe is left to Stage 3.
/// </remarks>
internal sealed class AudioTagReader
{
    private const char ValueSeparator = '\u001F';

    private readonly Func<string, Track> _open;
    private readonly ILogger<AudioTagReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTagReader"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public AudioTagReader(ILogger<AudioTagReader> logger)
        : this(path => new Track(path), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTagReader"/> class.
    /// </summary>
    /// <param name="open">Opens a file.</param>
    /// <param name="logger">The logger.</param>
    internal AudioTagReader(Func<string, Track> open, ILogger<AudioTagReader> logger)
    {
        _open = open;
        _logger = logger;

        // These settings are global. They must be the same as in AudioFileProber, which uses the same tags later.
        ATL.Settings.DisplayValueSeparator = ValueSeparator;
        ATL.Settings.UseFileNameWhenNoTitle = false;
        ATL.Settings.ID3v2_separatev2v3Values = false;
    }

    /// <summary>
    /// Reads the tags of a file, and keeps them for Stage 3.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context. The library options define how tags with several artists are split.</param>
    /// <returns>The fields, or <c>null</c> if the file cannot be read.</returns>
    public ParsedMediaInfo? Read(ScannedFile file, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(context);

        AudioTags track;
        try
        {
            track = new AudioTags(_open(file.Path));
        }
#pragma warning disable CA1031 // The library throws all kinds of exceptions on broken files, and none of them should stop the scan.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogWarning(ex, "Unable to read the tags of {Path}, identifying it by its path", file.Path);
            return null;
        }

        context.Scope.AddContent(new FileContent(file.Path, file.LastModifiedUtc, file.LibraryId, track, track.GetSize()));
        var options = context.LibraryOptions;
        var artists = ReadArtists(track, track.Artist, "ARTISTS", options);
        var albumArtists = ReadArtists(track, track.AlbumArtist, "ALBUMARTISTS", options);

        return new ParsedMediaInfo
        {
            Name = Clean(track.Title),
            Album = Clean(track.Album),
            Artists = artists,
            AlbumArtists = albumArtists.Count > 0 ? albumArtists : artists,
            Year = track.Year is > 0 ? track.Year : null,
            IndexNumber = track.TrackNumber is > 0 ? track.TrackNumber : null,
            ParentIndexNumber = track.DiscNumber is > 0 ? track.DiscNumber : null
        };
    }

    // Some editors write a null character, with garbage after it.
    private static string? Clean(string? tag)
        => tag?.TruncateAtNull().Trim() is { Length: > 0 } value ? value : null;

    private static IReadOnlyList<string> ReadArtists(AudioTags track, string? standardTag, string listTag, LibraryOptions options)
    {
        var value = Clean(standardTag);
        if (options.PreferNonstandardArtistsTag
            && (track.AdditionalFields.TryGetValue(listTag, out var list) || track.AdditionalFields.TryGetValue("track." + listTag.ToLowerInvariant(), out list)))
        {
            value = Clean(list) ?? value;
        }

        IEnumerable<string> names = value?.Split(ValueSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        if (options.UseCustomTagDelimiters)
        {
            names = names.SelectMany(n => Split(n, options.GetCustomTagDelimiters(), options.DelimiterWhitelist));
        }

        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Names on the whitelist, such as "AC/DC", contain a delimiter themselves.
    private static IEnumerable<string> Split(string value, char[] delimiters, string[] whitelist)
    {
        var names = new List<string>();
        foreach (var name in whitelist.Where(n => !string.IsNullOrWhiteSpace(n) && value.Contains(n, StringComparison.OrdinalIgnoreCase)))
        {
            names.Add(name);
            value = value.Replace(name, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        names.AddRange(value.Split(delimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return names;
    }
}
