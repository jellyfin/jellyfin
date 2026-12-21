using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Creates the libraries, and later changes them. The same size always gives the same files.
/// </summary>
public sealed class LibraryGenerator
{
    private const int EpisodesPerSeason = 20;
    private const int EpisodesPerSeries = 3 * EpisodesPerSeason;
    private const int TracksPerAlbum = 12;
    private const int TracksPerArtist = 3 * TracksPerAlbum;
    private const int MoviesPerGroup = 50;
    private const int ArtistsPerGroup = 5;

    // The numbers of the movies and artists in the group that a change adds, far above those of the libraries themselves.
    private const int FirstMovieOfNewGroup = 2_000 * MoviesPerGroup;
    private const int FirstArtistOfNewGroup = 2_000 * ArtistsPerGroup;

    // Far above the number of any file of the libraries themselves.
    private const int FirstNewNumber = 1_000_000;

    private static readonly string[] _genres = ["Action", "Adventure", "Comedy", "Crime", "Drama", "Fantasy", "Horror", "Mystery", "Romance", "Thriller", "War", "Western"];
    private static readonly string[] _musicGenres = ["Blues", "Classical", "Electronic", "Folk", "Jazz", "Metal", "Pop", "Reggae", "Rock", "Soul"];
    private static readonly string[] _words = ["Harbor", "Winter", "Garden", "Signal", "River", "Mirror", "Station", "Orchard", "Lantern", "Meadow", "Compass", "Island", "Thunder", "Canyon", "Velvet", "Summit"];

    private readonly MediaTemplates _templates;
    private readonly string _root;
    private readonly int _episodes;
    private readonly int _tracks;
    private readonly int _movies;
    private readonly bool _isGrouped;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryGenerator"/> class.
    /// </summary>
    /// <param name="templates">The templates.</param>
    /// <param name="root">The folder that gets the libraries.</param>
    /// <param name="files">The number of media files.</param>
    /// <param name="isGrouped">Whether movies and artists lie in plain folders that group them, such as
    /// <c>Movies/&lt;group&gt;/&lt;movie&gt;</c>. Shows are not grouped: in a library for shows, such a folder would be the series.</param>
    public LibraryGenerator(MediaTemplates templates, string root, int files, bool isGrouped = false)
    {
        _templates = templates;
        _root = root;
        _isGrouped = isGrouped;
        _episodes = files * 65 / 100;
        _tracks = files * 25 / 100;
        _movies = files - _episodes - _tracks;
    }

    /// <summary>
    /// Creates the libraries.
    /// </summary>
    public void Create()
    {
        foreach (var library in new[] { "Shows", "Music", "Movies" })
        {
            Directory.CreateDirectory(Path.Combine(_root, library));
        }

        for (var i = 0; i < _episodes; i++)
        {
            WriteEpisode(i / EpisodesPerSeries, (i % EpisodesPerSeries) / EpisodesPerSeason, i % EpisodesPerSeason, i);
        }

        for (var i = 0; i < _tracks; i++)
        {
            WriteTrack(i / TracksPerArtist, (i % TracksPerArtist) / TracksPerAlbum, i % TracksPerAlbum, _episodes + i);
        }

        for (var i = 0; i < _movies; i++)
        {
            WriteMovie(i, _episodes + _tracks + i);
        }
    }

    /// <summary>
    /// Adds 1% of the media files, half of them in new series, albums and movies, replaces, deletes and renames 0.5% each, and
    /// edits 0.5% of the NFO files. If the libraries are grouped, also adds a new group with 50 movies and one with 5 artists.
    /// </summary>
    public void Change()
    {
        // Every file is chosen at most once, spread over the whole library.
        Change(Path.Combine(_root, "Shows"), "*.mkv", _episodes);
        Change(Path.Combine(_root, "Music"), "*.mp3", _tracks);
        Change(Path.Combine(_root, "Movies"), "*.mkv", _movies);

        var nfos = Directory.EnumerateFiles(_root, "*.nfo", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        foreach (var path in nfos.Where((_, i) => i % 200 == 150))
        {
            var text = File.ReadAllText(path);
            var end = text.LastIndexOf("</", StringComparison.Ordinal);
            File.WriteAllText(path, text.Insert(end, "<tagline>Edited</tagline>"));

            // A server ignores changes up to a minute after it has saved an item. The faster one must not get away with less work.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(10));
        }

        // Half of the new files are in new folders, the other half next to existing ones.
        var number = FirstNewNumber;
        for (var i = 0; i < _episodes / 100; i++)
        {
            var count = _episodes / 200;
            if (i < count)
            {
                WriteEpisode((_episodes / EpisodesPerSeries) + 1 + (i / EpisodesPerSeries), (i % EpisodesPerSeries) / EpisodesPerSeason, i % EpisodesPerSeason, number++, isNew: true);
            }
            else
            {
                // All series but the last one are complete, so each gets one more episode.
                var series = (i - count) % Math.Max(1, _episodes / EpisodesPerSeries);
                WriteEpisode(series, 0, EpisodesPerSeason + ((i - count) / Math.Max(1, _episodes / EpisodesPerSeries)), number++, isNew: true);
            }
        }

        for (var i = 0; i < _tracks / 100; i++)
        {
            var count = _tracks / 200;
            if (i < count)
            {
                WriteTrack((_tracks / TracksPerArtist) + 1 + (i / TracksPerArtist), (i % TracksPerArtist) / TracksPerAlbum, i % TracksPerAlbum, number++, isNew: true);
            }
            else
            {
                var artist = (i - count) % Math.Max(1, _tracks / TracksPerArtist);
                WriteTrack(artist, 0, TracksPerAlbum + ((i - count) / Math.Max(1, _tracks / TracksPerArtist)), number++, isNew: true);
            }
        }

        // A second file in the folder of a movie would be a version of it.
        for (var i = 0; i < _movies / 100; i++)
        {
            WriteMovie(_movies + i, number++, isNew: true);
        }

        // A new folder full of new media while others are deleted: none of it can have been moved, as no size matches.
        if (_isGrouped)
        {
            for (var i = 0; i < MoviesPerGroup; i++)
            {
                WriteMovie(FirstMovieOfNewGroup + i, number++, isNew: true);
            }

            for (var i = 0; i < ArtistsPerGroup * TracksPerArtist; i++)
            {
                WriteTrack(FirstArtistOfNewGroup + (i / TracksPerArtist), (i % TracksPerArtist) / TracksPerAlbum, i % TracksPerAlbum, number++, isNew: true);
            }
        }
    }

    private static string GetName(int number, int salt)
    {
        // Three syllables without any digits, so that nothing in a name looks like a season, an episode or a year.
        const string Consonants = "bdfgklmnprstvz";
        const string Vowels = "aeiou";
        var syllables = Consonants.Length * Vowels.Length;
        var value = number + (salt * 70_001);
        Span<char> name = stackalloc char[6];
        for (var i = 0; i < 3; i++)
        {
            var syllable = value % syllables;
            value /= syllables;
            name[i * 2] = Consonants[syllable % Consonants.Length];
            name[(i * 2) + 1] = Vowels[syllable / Consonants.Length];
        }

        name[0] = char.ToUpperInvariant(name[0]);
        return $"{name} {_words[number % _words.Length]}";
    }

    // Three syllables and a word, like the other names, so that nothing in it looks like a box set, a season or a year.
    private static string GetGroupName(int group) => GetName(group, 9);

    private static string GetActors(int number, int count)
        => string.Concat(Enumerable.Range(0, count).Select(i => $"<actor><name>{GetName(((number * 7) + (i * 131)) % 5000, 4)}</name><role>Role {i + 1}</role><type>Actor</type></actor>"));

    private void Change(string library, string pattern, int count)
    {
        var files = Directory.EnumerateFiles(library, pattern, SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        for (var i = 0; i < count / 200; i++)
        {
            Replace(files[i * 200], FirstNewNumber + 500_000 + i);
            Delete(files[(i * 200) + 67]);
            Rename(files[(i * 200) + 133]);
        }
    }

    private static void Replace(string path, int number)
    {
        using var stream = File.OpenWrite(path);
        stream.SetLength(8192 + number);
    }

    private void Delete(string path)
    {
        if (IsMovie(path))
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
            return;
        }

        File.Delete(path);
        File.Delete(Path.ChangeExtension(path, ".nfo"));
    }

    private void Rename(string path)
    {
        if (IsMovie(path))
        {
            var folder = Path.GetDirectoryName(path)!;
            var name = "New " + Path.GetFileName(folder);
            var target = Path.Combine(Path.GetDirectoryName(folder)!, name);
            Directory.Move(folder, target);
            File.Move(Path.Combine(target, Path.GetFileName(path)), Path.Combine(target, name + ".mkv"));
            return;
        }

        var renamed = Path.ChangeExtension(path, null) + " Remastered";
        File.Move(path, renamed + Path.GetExtension(path));
        if (File.Exists(Path.ChangeExtension(path, ".nfo")))
        {
            File.Move(Path.ChangeExtension(path, ".nfo"), renamed + ".nfo");
        }
    }

    private bool IsMovie(string path) => path.StartsWith(Path.Combine(_root, "Movies"), StringComparison.Ordinal);

    private void WriteEpisode(int series, int season, int episode, int number, bool isNew = false)
    {
        var name = GetName(series, 1);
        var seriesFolder = Path.Combine(_root, "Shows", name);
        var folder = Path.Combine(seriesFolder, $"Season {season + 1}");
        if (!Directory.Exists(seriesFolder))
        {
            Directory.CreateDirectory(seriesFolder);
            MediaTemplates.WriteNfo(
                Path.Combine(seriesFolder, "tvshow.nfo"),
                number,
                $"<tvshow><title>{name}</title><year>{1980 + (series % 40)}</year><plot>The story of {name}.</plot><genre>{_genres[series % _genres.Length]}</genre><genre>{_genres[(series + 5) % _genres.Length]}</genre><studio>Studio {GetName(series % 50, 5)}</studio><uniqueid type=\"tvdb\">{900_000 + series}</uniqueid>{GetActors(series, 8)}</tvshow>");
            _templates.WritePoster(seriesFolder, number);
        }

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{name} S{season + 1:00}E{episode + 1:00}");
        _templates.WriteVideo(path + ".mkv", number, isNew);
        if (number % 10 == 0)
        {
            MediaTemplates.WriteNfo(
                path + ".nfo",
                number,
                $"<episodedetails><title>{GetName(number, 2)}</title><season>{season + 1}</season><episode>{episode + 1}</episode><plot>What happens in {name}.</plot><aired>{1980 + (series % 40)}-03-{episode + 1:00}</aired>{GetActors(number, 2)}</episodedetails>");
        }
    }

    private void WriteTrack(int artist, int album, int track, int number, bool isNew = false)
    {
        var artistName = GetName(artist, 3);
        var albumName = GetName((artist * 3) + album, 6);
        var genre = _musicGenres[artist % _musicGenres.Length];
        var year = (1970 + (artist % 50)).ToString(CultureInfo.InvariantCulture);
        var artistFolder = _isGrouped
            ? Path.Combine(_root, "Music", GetGroupName(artist / ArtistsPerGroup), artistName)
            : Path.Combine(_root, "Music", artistName);
        var folder = Path.Combine(artistFolder, albumName);
        if (!Directory.Exists(artistFolder))
        {
            Directory.CreateDirectory(artistFolder);
            MediaTemplates.WriteNfo(Path.Combine(artistFolder, "artist.nfo"), number, $"<artist><name>{artistName}</name><biography>The life of {artistName}.</biography><genre>{genre}</genre></artist>");
        }

        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
            MediaTemplates.WriteNfo(Path.Combine(folder, "album.nfo"), number, $"<album><title>{albumName}</title><year>{year}</year><review>About {albumName}.</review><genre>{genre}</genre></album>");
            _templates.WritePoster(folder, number);
        }

        var title = GetName(number, 7);
        _templates.WriteAudio(
            Path.Combine(folder, $"{track + 1:00} - {title}.mp3"),
            number,
            [("TIT2", title), ("TPE1", artistName), ("TPE2", artistName), ("TALB", albumName), ("TRCK", (track + 1).ToString(CultureInfo.InvariantCulture)), ("TYER", year), ("TCON", genre)],
            isNew);
    }

    private void WriteMovie(int movie, int number, bool isNew = false)
    {
        var name = GetName(movie, 8);
        var year = 1950 + (movie % 70);
        var folder = _isGrouped
            ? Path.Combine(_root, "Movies", GetGroupName(movie / MoviesPerGroup), $"{name} ({year})")
            : Path.Combine(_root, "Movies", $"{name} ({year})");
        Directory.CreateDirectory(folder);
        _templates.WriteVideo(Path.Combine(folder, $"{name} ({year}).mkv"), number, isNew);
        MediaTemplates.WriteNfo(
            Path.Combine(folder, "movie.nfo"),
            number,
            $"<movie><title>{name}</title><year>{year}</year><plot>The story of {name}.</plot><genre>{_genres[movie % _genres.Length]}</genre><genre>{_genres[(movie + 3) % _genres.Length]}</genre><studio>Studio {GetName(movie % 200, 5)}</studio><uniqueid type=\"imdb\">tt{9_000_000 + movie}</uniqueid>{GetActors(movie, 10)}</movie>");
        _templates.WritePoster(folder, number);
    }
}
