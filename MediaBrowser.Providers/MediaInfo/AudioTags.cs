using System;
using System.Collections.Generic;
using System.Linq;
using ATL;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// The tags of an audio file. A <see cref="Track"/> also has everything that is needed to write the file, which takes several times the
/// memory.
/// </summary>
public sealed class AudioTags
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTags"/> class.
    /// </summary>
    /// <param name="track">The file, as it was read.</param>
    public AudioTags(Track track)
    {
        ArgumentNullException.ThrowIfNull(track);

        Path = track.Path;
        HasOnlyId3v1 = track.MetadataFormats.All(f => string.Equals(f.ShortName, "ID3v1", StringComparison.OrdinalIgnoreCase));
        Title = track.Title;
        Album = track.Album;
        Artist = track.Artist;
        AlbumArtist = track.AlbumArtist;
        Composer = track.Composer;
        Genre = track.Genre;
        Description = track.Description;
        Comment = track.Comment;
        Publisher = track.Publisher;
        Year = track.Year;
        Date = track.Date;
        TrackNumber = track.TrackNumber;
        DiscNumber = track.DiscNumber;
        AdditionalFields = new Dictionary<string, string>(track.AdditionalFields);
        Lyrics = track.Lyrics.ToArray();
    }

    /// <summary>
    /// Gets the path of the file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Gets a value indicating whether the file has no other tags than ID3v1, whose fields are short.
    /// </summary>
    public bool HasOnlyId3v1 { get; }

    /// <summary>
    /// Gets the title.
    /// </summary>
    public string? Title { get; }

    /// <summary>
    /// Gets the album.
    /// </summary>
    public string? Album { get; }

    /// <summary>
    /// Gets the artists.
    /// </summary>
    public string? Artist { get; }

    /// <summary>
    /// Gets the artists of the album.
    /// </summary>
    public string? AlbumArtist { get; }

    /// <summary>
    /// Gets the composers.
    /// </summary>
    public string? Composer { get; }

    /// <summary>
    /// Gets the genres.
    /// </summary>
    public string? Genre { get; }

    /// <summary>
    /// Gets the description.
    /// </summary>
    public string? Description { get; }

    /// <summary>
    /// Gets the comment.
    /// </summary>
    public string? Comment { get; }

    /// <summary>
    /// Gets the publisher.
    /// </summary>
    public string? Publisher { get; }

    /// <summary>
    /// Gets the year.
    /// </summary>
    public int? Year { get; }

    /// <summary>
    /// Gets the date.
    /// </summary>
    public DateTime? Date { get; }

    /// <summary>
    /// Gets the number of the track.
    /// </summary>
    public int? TrackNumber { get; }

    /// <summary>
    /// Gets the number of the disc.
    /// </summary>
    public int? DiscNumber { get; }

    /// <summary>
    /// Gets all other text fields.
    /// </summary>
    public IReadOnlyDictionary<string, string> AdditionalFields { get; }

    /// <summary>
    /// Gets the lyrics.
    /// </summary>
    public IReadOnlyList<LyricsInfo> Lyrics { get; }

    /// <summary>
    /// Reads the tags of a file.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The tags.</returns>
    public static AudioTags Read(string path) => new(new Track(path));

    /// <summary>
    /// Gets about how many bytes the tags take in memory.
    /// </summary>
    /// <returns>The number of bytes.</returns>
    public long GetSize()
    {
        // A character takes two bytes, and every string and line of lyrics some more.
        const int Overhead = 64;
        var fields = new[] { Title, Album, Artist, AlbumArtist, Composer, Genre, Description, Comment, Publisher }
            .Concat(AdditionalFields.Keys)
            .Concat(AdditionalFields.Values)
            .Concat(Lyrics.Select(l => l.UnsynchronizedLyrics))
            .Concat(Lyrics.SelectMany(l => l.SynchronizedLyrics ?? []).Select(l => l.Text));
        return (10 * Overhead) + fields.Sum(f => Overhead + (2L * (f?.Length ?? 0)));
    }
}
