using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Video;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Extras;

/// <summary>
/// Identifies trailers, samples, theme songs and other extras, and the item each one belongs to.
/// </summary>
/// <remarks>
/// It runs first and its answer is final. An extra without an owner is dropped, as it must never show up as an item in
/// the library.
/// </remarks>
internal sealed class ExtraClassifier : IFileClassificationProvider
{
    private readonly NamingOptions _namingOptions;
    private readonly VideoFolderReader _videos;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExtraClassifier"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="videos">The video folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public ExtraClassifier(NamingOptions namingOptions, VideoFolderReader videos, FolderChainReader folderChain)
    {
        _namingOptions = namingOptions;
        _videos = videos;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Extra";

    /// <inheritdoc />
    public int Order => 0;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context) => !context.Root.HasPlaylistFolders;

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(Classify(file, context));

    private IdentificationResult? Classify(ScannedFile file, ScanContext context)
    {
        var folderPath = Path.GetDirectoryName(file.Path)!;
        var folders = _folderChain.GetFolders(file, context);

        // Directly below the library root there is nothing an extra could belong to, so "Shorts" is an ordinary folder there.
        var extrasFolderIndex = folders.Skip(1).ToList().FindIndex(f => _namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name)) + 1;
        var isInExtrasFolder = extrasFolderIndex > 0;

        var extra = ExtraRuleResolver.GetExtraInfo(file.Path, _namingOptions, isInExtrasFolder ? context.Root.Path : folderPath);
        if (extra.ExtraType is not { } extraType || extra.Rule is null)
        {
            return isInExtrasFolder ? IdentificationResult.NotAnItem(file) : null;
        }

        if (isInExtrasFolder && extrasFolderIndex != folders.Count - 1)
        {
            return IdentificationResult.NotAnItem(file);
        }

        var ownerFolders = isInExtrasFolder ? folders.Take(extrasFolderIndex).ToList() : folders;
        var name = Path.GetFileNameWithoutExtension(file.Path);
        var cleanName = CleanName(name, out var year);
        if (FindOwner(name, year, ownerFolders, context) is not { } owner)
        {
            return IdentificationResult.NotAnItem(file);
        }

        var isNamedAfterOwner = extra.Rule.RuleType == ExtraRuleType.Filename
            || (extra.Rule.RuleType == ExtraRuleType.Suffix
                && string.Equals(cleanName, CleanName(owner.Name, out _), StringComparison.OrdinalIgnoreCase));

        return new IdentificationResult
        {
            File = file,
            IsConclusive = true,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.Extra,
                    Info = new ParsedMediaInfo
                    {
                        Name = isNamedAfterOwner ? null : cleanName,
                        Year = year,
                        ExtraType = extraType
                    },
                    Containers = [ContainerKey.FromPath(ContainerKind.ExtrasOwner, owner.Path)]
                }
            ]
        };
    }

    private (string Path, string Name)? FindOwner(string extraName, int? extraYear, IReadOnlyList<LibraryFolder> folders, ScanContext context)
    {
        var folder = folders.Count > 0 ? folders[^1] : null;
        if (folder is { IsItem: true } or { Kind: not (null or ContainerKind.Folder or ContainerKind.AudioBook) })
        {
            return (folder.Path, folder.Name);
        }

        if (VideoFolderReader.GetKind(context, folders) is not { } kind)
        {
            return null;
        }

        var videos = _videos.Read(folder?.Path ?? context.Root.Path, kind, folders, context);
        var owner = (folder is not null && videos.Items is [{ } onlyVideo] ? onlyVideo : null) ?? videos.Items
            .Where(v => IsNamedAfter(extraName, extraYear, v))
            .MaxBy(v => Path.GetFileNameWithoutExtension(v.Path).Length);

        return owner is null ? null : (owner.Path, owner.IsDirectory ? Path.GetFileName(owner.Path) : Path.GetFileNameWithoutExtension(owner.Path));
    }

    private bool IsNamedAfter(string extraName, int? extraYear, VideoItem video)
    {
        var videoFileName = video.IsDirectory ? Path.GetFileName(video.Path) : Path.GetFileNameWithoutExtension(video.Path);
        return StartsWith(extraName, videoFileName)
            || (StartsWith(extraName, CleanName(videoFileName, out var year)) && year == extraYear);
    }

    // The match has to end at a separator. The trailer of "Up 2" is not one of "Up".
    private bool StartsWith(string name, string prefix)
    {
        var trimmed = prefix.AsSpan().TrimEnd().TrimEnd(_namingOptions.VideoFlagDelimiters).TrimEnd();
        return !trimmed.IsEmpty
            && name.AsSpan().StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
            && (name.Length == trimmed.Length || !char.IsLetterOrDigit(name[trimmed.Length]));
    }

    private string CleanName(string name, out int? year)
    {
        var result = VideoResolver.CleanDateTime(name, _namingOptions);
        year = result.Year;
        return VideoResolver.TryCleanString(result.Name, _namingOptions, out var cleaned) ? cleaned : result.Name;
    }
}
