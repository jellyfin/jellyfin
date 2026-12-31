using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using MediaBrowser.Common.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identification.Sidecars;

/// <summary>
/// Reads from NFO and XML files only what helps to identify an item: the type, provider IDs, title, year and numbers.
/// </summary>
/// <remarks>
/// Everything else in these files is imported by Stage 3. Files are often not valid XML: Kodi allows links after the
/// closing tag, files with nothing but a link, and one block after another for a file with several episodes. Whatever
/// can be read is used.
/// </remarks>
internal sealed class SidecarHintReader
{
    private const string EpisodeElement = "episodedetails";
    private const string SeriesElement = "tvshow";

    private static readonly XmlReaderSettings _xmlSettings = new()
    {
        ValidationType = ValidationType.None,
        CheckCharacters = false,
        IgnoreProcessingInstructions = true,
        IgnoreComments = true
    };

    private static readonly Dictionary<string, string> _providersByElement = CreateProviderMap();

    private readonly Func<string, string> _readText;
    private readonly ILogger<SidecarHintReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SidecarHintReader"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public SidecarHintReader(ILogger<SidecarHintReader> logger)
        : this(File.ReadAllText, logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SidecarHintReader"/> class.
    /// </summary>
    /// <param name="readText">Reads the content of a file.</param>
    /// <param name="logger">The logger.</param>
    internal SidecarHintReader(Func<string, string> readText, ILogger<SidecarHintReader> logger)
    {
        _readText = readText;
        _logger = logger;
    }

    /// <summary>
    /// Reads the NFO file of a video.
    /// </summary>
    /// <param name="file">The video.</param>
    /// <param name="hasOwnFolder">Whether the folder of the video has no other media, so that <c>movie.nfo</c> is about it.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The hints, or <c>null</c> if there is no NFO file or nothing in it.</returns>
    public SidecarHints? ReadNfo(ScannedFile file, bool hasOwnFolder, ScanContext context)
    {
        var name = file.IsDirectory ? Path.GetFileName(file.Path) : Path.GetFileNameWithoutExtension(file.Path);
        string[] fileNames = file.IsDirectory
            ? ["VIDEO_TS.nfo", "movie.nfo", name + ".nfo"]
            : hasOwnFolder ? ["movie.nfo", name + ".nfo"] : [name + ".nfo"];

        var path = fileNames
            .Select(n => file.SidecarPaths.FirstOrDefault(p => string.Equals(Path.GetFileName(p), n, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(p => p is not null);
        return path is null ? null : Read(path, context);
    }

    /// <summary>
    /// Reads an NFO or XML file, and keeps its text for Stage 3.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The hints, or <c>null</c> if the file cannot be read or has none.</returns>
    public SidecarHints? Read(string path, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        string text;
        try
        {
            text = context.Scope.FindContent(path)?.Value as string ?? ReadText(path, context);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to read {Path}, identifying its item without it", path);
            return null;
        }

        var end = text.LastIndexOf("</", StringComparison.Ordinal);
        end = end < 0 ? -1 : text.IndexOf('>', end, StringComparison.Ordinal);

        var items = SplitItems(text[..(end + 1)]).Select(ReadItem).OfType<SidecarHints>().ToList();
        var hints = items.Count > 1 ? Combine(items) : items.FirstOrDefault();

        var linkedIds = ReadLinks(text.AsSpan(end + 1), hints?.RootElement);
        if (linkedIds.Count == 0)
        {
            return hints;
        }

        // Links come last in the file and are what the user added by hand, so they win.
        hints ??= new SidecarHints(null, ParsedMediaInfo.Empty);
        foreach (var (provider, id) in hints.Info.ProviderIds)
        {
            linkedIds.TryAdd(provider, id);
        }

        return hints with { Info = hints.Info with { ProviderIds = linkedIds } };
    }

    private string ReadText(string path, ScanContext context)
    {
        var text = _readText(path);

        // The folder was listed before the file is read. If the file has changed since then, Stage 3 finds another date and reads it again.
        var entries = context.DirectoryService.GetFileSystemEntries(Path.GetDirectoryName(path)!);
        if (Array.Find(entries, e => string.Equals(e.FullName, path, StringComparison.Ordinal)) is { } entry)
        {
            context.Scope.AddContent(new FileContent(path, entry.LastWriteTimeUtc, context.Root.LibraryId, text, 2L * text.Length));
        }

        return text;
    }

    private static Dictionary<string, string> CreateProviderMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in Enum.GetNames<MetadataProvider>().Where(n => n != nameof(MetadataProvider.Custom)))
        {
            map[provider] = provider;
            map[provider + "Id"] = provider;
        }

        map["imdb_id"] = nameof(MetadataProvider.Imdb);
        map["collectionnumber"] = nameof(MetadataProvider.TmdbCollection);
        map["tmdbcolid"] = nameof(MetadataProvider.TmdbCollection);
        map["tmdbcol"] = nameof(MetadataProvider.TmdbCollection);
        return map;
    }

    private static IEnumerable<string> SplitItems(string text)
    {
        const string ClosingTag = "</" + EpisodeElement + ">";
        var start = 0;
        int end;
        while ((end = text.IndexOf(ClosingTag, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            end += ClosingTag.Length;
            yield return text[start..end];
            start = end;
        }

        if (start == 0)
        {
            yield return text;
        }
    }

    private static SidecarHints? ReadItem(string xml)
    {
        string? rootElement = null;
        var fields = new Fields();
        try
        {
            using var stringReader = new StringReader(xml.TrimStart());
            using var reader = XmlReader.Create(stringReader, _xmlSettings);
            if (reader.MoveToContent() != XmlNodeType.Element)
            {
                return null;
            }

            rootElement = reader.Name.ToLowerInvariant();
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && Fields.IsKnown(reader.Name))
                {
                    fields.Add((XElement)XNode.ReadFrom(reader));
                }
                else if (reader.NodeType == XmlNodeType.Element)
                {
                    reader.Skip();
                }
                else
                {
                    reader.Read();
                }
            }
        }
        catch (XmlException)
        {
            // Keep what came before the error.
        }

        return rootElement is null ? null : new SidecarHints(rootElement, fields.ToInfo());
    }

    // A file that holds several episodes has one block for each of them.
    private static SidecarHints Combine(List<SidecarHints> items)
    {
        var sorted = items.OrderBy(i => i.Info.IndexNumber ?? int.MaxValue).ToList();
        var first = sorted[0];
        return first with
        {
            Info = first.Info with
            {
                Name = string.Join(" / ", sorted.Select(i => i.Info.Name).Where(n => !string.IsNullOrEmpty(n))) is { Length: > 0 } name ? name : null,
                IndexNumberEnd = sorted.Skip(1).Select(i => i.Info.IndexNumber).Append(first.Info.IndexNumberEnd).Max()
            }
        };
    }

    private static Dictionary<string, string> ReadLinks(ReadOnlySpan<char> text, string? rootElement)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ProviderIdParsers.TryFindImdbId(text, out var imdbId))
        {
            ids[nameof(MetadataProvider.Imdb)] = imdbId.ToString();
        }

        if (rootElement != SeriesElement && ProviderIdParsers.TryFindTmdbMovieId(text, out var movieId))
        {
            ids[nameof(MetadataProvider.Tmdb)] = movieId.ToString();
        }

        if (rootElement == SeriesElement)
        {
            if (ProviderIdParsers.TryFindTmdbSeriesId(text, out var seriesId))
            {
                ids[nameof(MetadataProvider.Tmdb)] = seriesId.ToString();
            }

            if (ProviderIdParsers.TryFindTvdbId(text, out var tvdbId))
            {
                ids[nameof(MetadataProvider.Tvdb)] = tvdbId.ToString();
            }
        }

        return ids;
    }

    private sealed class Fields
    {
        private static readonly HashSet<string> _elements = new(
            [
                "title", "name", "localtitle", "seasonname", "year", "productionyear",
                "aired", "formed", "premiered", "releasedate", "premieredate", "firstaired",
                "season", "episode", "episodenumberend", "seasonnumber", "showtitle", "album", "artist",
                "id", "uniqueid", "set"
            ],
            StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _providerIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _artists = [];
        private ParsedMediaInfo _info = ParsedMediaInfo.Empty;

        public static bool IsKnown(string element) => _elements.Contains(element) || _providersByElement.ContainsKey(element);

        public void Add(XElement element)
        {
            var value = element.Value.Trim();
            switch (element.Name.LocalName.ToLowerInvariant())
            {
                case "id":
                    AddProviderId(nameof(MetadataProvider.Tmdb), element.Attribute("TMDB")?.Value);
                    AddProviderId(nameof(MetadataProvider.Tvdb), element.Attribute("TVDB")?.Value);
                    AddProviderId(nameof(MetadataProvider.Imdb), element.Attribute("IMDB")?.Value);

                    // The content can be anything, so only take what is certain.
                    if (value.StartsWith("tt", StringComparison.Ordinal) && element.Attribute("IMDB") is null)
                    {
                        AddProviderId(nameof(MetadataProvider.Imdb), value);
                    }

                    break;
                case "uniqueid":
                    if (element.Attribute("type")?.Value is { Length: > 0 } type)
                    {
                        AddProviderId(_providersByElement.GetValueOrDefault(type, type), value);
                    }

                    break;
                case "set":
                    AddProviderId(nameof(MetadataProvider.TmdbCollection), element.Attribute("tmdbcolid")?.Value);
                    break;
                case var name when _providersByElement.TryGetValue(name, out var provider):
                    AddProviderId(provider, value);
                    break;
                case var _ when value.Length == 0:
                    break;
                case "title" or "name" or "localtitle" or "seasonname":
                    _info = _info with { Name = value };
                    break;
                case "year" or "productionyear":
                    _info = _info with { Year = ParseNumber(value) is > 1850 and var year ? year : _info.Year };
                    break;
                case "aired" or "formed" or "premiered" or "releasedate" or "premieredate" or "firstaired":
                    if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
                    {
                        _info = _info with { PremiereDate = date };
                    }

                    break;
                case "season":
                    _info = _info with { ParentIndexNumber = ParseNumber(value) ?? _info.ParentIndexNumber };
                    break;
                case "episode" or "seasonnumber":
                    _info = _info with { IndexNumber = ParseNumber(value) ?? _info.IndexNumber };
                    break;
                case "episodenumberend":
                    _info = _info with { IndexNumberEnd = ParseNumber(value) ?? _info.IndexNumberEnd };
                    break;
                case "showtitle":
                    _info = _info with { SeriesName = value };
                    break;
                case "album":
                    _info = _info with { Album = value };
                    break;
                case "artist":
                    _artists.Add(value);
                    break;
            }
        }

        public ParsedMediaInfo ToInfo()
            => _info with { Year = _info.Year ?? _info.PremiereDate?.Year, Artists = _artists, ProviderIds = _providerIds };

        private static int? ParseNumber(string value)
            => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

        private void AddProviderId(string provider, string? id)
        {
            id = id?.Trim();
            if (ProviderIdsExtensions.IsValidProviderId(provider, id))
            {
                _providerIds[provider] = id!;
            }
        }
    }
}
