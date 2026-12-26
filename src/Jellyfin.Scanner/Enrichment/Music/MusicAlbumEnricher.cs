using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;

namespace Jellyfin.Scanner.Enrichment.Music;

/// <summary>
/// Enriches albums. Runs after the songs, which the album takes most of its metadata from.
/// </summary>
internal sealed class MusicAlbumEnricher : MetadataEnricher<MusicAlbum, AlbumInfo>
{
    private static readonly MetadataProvider[] _albumIds =
        [MetadataProvider.MusicBrainzAlbumArtist, MetadataProvider.MusicBrainzAlbum, MetadataProvider.MusicBrainzReleaseGroup];

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicAlbumEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public MusicAlbumEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override bool IsRefreshedWithContent => true;

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetChildren(MusicAlbum item, EnrichmentRun run)
        => item.GetRecursiveChildren(i => i is Audio);

    /// <inheritdoc />
    protected override ItemUpdateType UpdateFromChildren(MusicAlbum item, IReadOnlyList<BaseItem> children)
    {
        var changes = ChildMetadata.UpdatePremiereDate(item, children)
            | ChildMetadata.UpdateGenres(item, children)
            | ChildMetadata.UpdateStudios(item, children);

        var name = children.Select(i => i.Album).FirstOrDefault(i => !string.IsNullOrEmpty(i));
        if (name is not null && !item.LockedFields.Contains(MetadataField.Name))
        {
            changes |= Update(item.Name, name, v => item.Name = v);
        }

        var songs = children.Cast<Audio>().ToList();
        var artists = GetNamesByFrequency(songs.SelectMany(s => s.Artists));
        if (!item.Artists.SequenceEqual(artists, StringComparer.Ordinal))
        {
            item.Artists = artists;
            changes |= ItemUpdateType.MetadataEdit;
        }

        var albumArtists = GetNamesByFrequency(songs.SelectMany(s => s.AlbumArtists));
        if (!item.AlbumArtists.SequenceEqual(albumArtists, StringComparer.Ordinal))
        {
            item.AlbumArtists = albumArtists;
            changes |= ItemUpdateType.MetadataEdit;
        }

        foreach (var provider in _albumIds)
        {
            var id = songs.Select(s => s.GetProviderId(provider)).GroupBy(i => i).MaxBy(g => g.Count())?.Key;
            if (!string.IsNullOrEmpty(id) && !string.Equals(id, item.GetProviderId(provider), StringComparison.OrdinalIgnoreCase))
            {
                item.SetProviderId(provider, id);
                changes |= ItemUpdateType.MetadataEdit;
            }
        }

        return changes;
    }

    /// <inheritdoc />
    protected override IReadOnlyList<PersonInfo>? GetFoundPeople(MusicAlbum item, IReadOnlyList<PersonInfo>? found)
    {
        if (item.AlbumArtists.Count == 0 && item.Artists.Count == 0)
        {
            return found;
        }

        var people = new List<PersonInfo>();
        foreach (var (name, type) in item.AlbumArtists.Select(a => (a, PersonKind.AlbumArtist)).Concat(item.Artists.Select(a => (a, PersonKind.Artist))))
        {
            if (!string.IsNullOrWhiteSpace(name))
            {
                PeopleHelper.AddPerson(people, new PersonInfo { Name = name, Type = type });
            }
        }

        return people;
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<MusicAlbum> source, MetadataResult<MusicAlbum> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        target.Item.Artists = replaceData || target.Item.Artists.Count == 0
            ? source.Item.Artists
            : target.Item.Artists.Union(source.Item.Artists, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] GetNamesByFrequency(IEnumerable<string> names)
        => names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).ToArray();
}
