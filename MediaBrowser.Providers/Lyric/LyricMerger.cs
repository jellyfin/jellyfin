using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MediaBrowser.Model.Lyrics;

namespace MediaBrowser.Providers.Lyric;

/// <summary>
/// Combines complementary lyric sources without replacing the best timing.
/// </summary>
internal static partial class LyricMerger
{
    internal static LyricDto? Merge(IEnumerable<LyricDto> sources)
    {
        var candidates = Prepare(sources.Where(s => Main(s).Count > 0))
            .OrderByDescending(s => Precision(Main(s.Data)))
            .ThenByDescending(s => Main(s.Data).Count(l => l.Syllables.Count > 0) / (double)Main(s.Data).Count)
            .ThenByDescending(s => s.Data.Metadata.Artists.Count + (s.Data.Tracks.First(t => t.Type == LyricTrackType.Main).Language is null ? 0 : 1))
            .ThenByDescending(s => Main(s.Data).Count(l => l.Start.HasValue))
            .ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var primary = candidates[0].Data;
        var main = Main(primary);
        var background = Background(primary);
        var backgroundsByParent = background
            .Where(l => l.ParentKey is not null)
            .GroupBy(l => l.ParentKey!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var mainIndexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in main.Select((line, index) => (line.SourceKey, index))
            .Where(pair => pair.SourceKey is not null)
            .GroupBy(pair => pair.SourceKey!, StringComparer.Ordinal)
            .Where(group => group.Count() == 1))
        {
            mainIndexByKey[group.Key] = group.First().index;
        }

        var tracks = primary.Tracks.Select(t => new LyricTrack { Type = t.Type, Language = t.Language, Lines = t.Lines.ToArray() }).ToList();
        foreach (var entry in candidates.Skip(1))
        {
            var source = entry.Data;
            var otherMain = Main(source);
            var alignment = AlignGroups(main, otherMain, backgroundsByParent);
            foreach (var otherTrack in source.Tracks.Where(t => t.Type is LyricTrackType.Translation or LyricTrackType.Phonetic))
            {
                var sourceMappings = BuildSourceMappings(otherTrack, otherMain, entry.Pairs);
                var target = tracks.FirstOrDefault(t => t.Type == otherTrack.Type && SameLanguage(t.Language, otherTrack.Language));
                if (target is null && otherTrack.Language is null)
                {
                    target = FindMatchingUnlabelledTrack(tracks, main, otherTrack, sourceMappings, alignment);
                }

                if (target is null)
                {
                    target = new LyricTrack { Type = otherTrack.Type, Language = otherTrack.Language };
                    tracks.Add(target);
                }

                var lines = target.Lines.ToList();
                var sortPositions = new Dictionary<LyricLine, (int MainIndex, int SubOrder, long Start)>();
                var covered = new HashSet<int>();
                var coveredBackground = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < target.Lines.Count; i++)
                {
                    var existing = target.Lines[i];
                    if (existing.ParentKey is not null)
                    {
                        if (existing.SourceKey is not null)
                        {
                            coveredBackground.Add(existing.SourceKey);
                        }

                        var parentIndex = ResolveParentIndex(main, mainIndexByKey, existing);
                        sortPositions[existing] = (parentIndex >= 0 ? parentIndex : main.Count, 1, existing.Start ?? long.MaxValue);
                        continue;
                    }

                    var index = FindLine(main, existing, target.Lines.Count == main.Count ? i : -1);
                    if (index >= 0)
                    {
                        covered.Add(index);
                    }

                    sortPositions[existing] = (index >= 0 ? index : main.Count, 0, existing.Start ?? long.MaxValue);
                }

                var additions = new Dictionary<int, (int End, List<string> Text)>();
                var backgroundAdditions = new Dictionary<LyricLine, (int ParentIndex, string Text)>();
                for (var i = 0; i < otherTrack.Lines.Count; i++)
                {
                    var line = otherTrack.Lines[i];
                    var sourceIndex = sourceMappings[i];
                    if (sourceIndex < 0)
                    {
                        continue;
                    }

                    if (!alignment.TryGetValue(sourceIndex, out var span))
                    {
                        TryMatchStandaloneBackground(
                            background,
                            mainIndexByKey,
                            coveredBackground,
                            backgroundAdditions,
                            otherMain[sourceIndex],
                            line.Text);
                        continue;
                    }

                    var lineText = line.Text;
                    if (span.Start == span.End)
                    {
                        var anchorLine = main[span.Start];
                        if (anchorLine.SourceKey is not null
                            && backgroundsByParent.TryGetValue(anchorLine.SourceKey, out var bgChildren)
                            && bgChildren.Length == 1
                            && TryExtractParenthesizedBackground(otherMain[sourceIndex].Text, bgChildren[0].Text, lineText, out var strippedMainText, out var extractedBgText))
                        {
                            lineText = strippedMainText;
                            var bgTarget = bgChildren[0];
                            if (bgTarget.SourceKey is not null
                                && !coveredBackground.Contains(bgTarget.SourceKey)
                                && !backgroundAdditions.ContainsKey(bgTarget))
                            {
                                backgroundAdditions[bgTarget] = (span.Start, extractedBgText);
                            }
                        }
                    }

                    if (covered.Contains(span.Start))
                    {
                        continue;
                    }

                    if (!additions.TryGetValue(span.Start, out var addition))
                    {
                        addition = (span.End, []);
                    }

                    if (!addition.Text.Any(text => Normalize(text) == Normalize(lineText)))
                    {
                        addition.Text.Add(lineText);
                    }

                    additions[span.Start] = (Math.Max(addition.End, span.End), addition.Text);
                }

                foreach (var (mainIndex, addition) in additions)
                {
                    var anchor = main[mainIndex];
                    var added = new LyricLine(string.Join('\n', addition.Text), anchor.Start)
                    {
                        End = main[addition.End].End,
                        ArtistIds = anchor.ArtistIds,
                        SourceKey = anchor.SourceKey
                    };
                    lines.Add(added);
                    sortPositions[added] = (mainIndex, 0, added.Start ?? long.MaxValue);
                }

                foreach (var (bgTarget, (parentIndex, bgText)) in backgroundAdditions)
                {
                    var addedBg = new LyricLine(bgText, bgTarget.Start)
                    {
                        End = bgTarget.End,
                        ArtistIds = bgTarget.ArtistIds,
                        SourceKey = bgTarget.SourceKey,
                        ParentKey = bgTarget.ParentKey
                    };
                    lines.Add(addedBg);
                    sortPositions[addedBg] = (parentIndex, 1, addedBg.Start ?? long.MaxValue);
                }

                // Sorting by base-line position preserves order for both synced and unsynced lyrics,
                // keeping background captions anchored right after their parent main line.
                target.Lines = lines
                    .OrderBy(l => sortPositions.GetValueOrDefault(l, (main.Count, 0, l.Start ?? long.MaxValue)))
                    .ToArray();
            }
        }

        return new LyricDto { Metadata = primary.Metadata, Tracks = tracks.Where(t => t.Lines.Count > 0).ToArray() };
    }

    private static Source[] Prepare(IEnumerable<LyricDto> sources)
    {
        var entries = sources.Select(source =>
        {
            if (source.Tracks.Any(t => t.Type != LyricTrackType.Main))
            {
                return new Source(source, source, null);
            }

            var split = SplitBilingual(Main(source));
            if (split.Count == 1)
            {
                return new Source(source, source, null);
            }

            split[0].Language = source.Tracks.First(t => t.Type == LyricTrackType.Main).Language;
            var raw = Main(source).Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToArray();
            var pairs = new Dictionary<LyricLine, LyricLine>();
            foreach (var translated in split[1].Lines)
            {
                var index = Array.IndexOf(raw, translated);
                if (index > 0)
                {
                    pairs[translated] = raw[index - 1];
                }
            }

            return new Source(new LyricDto { Metadata = source.Metadata, Tracks = split }, source, pairs);
        }).ToArray();
        var anchors = entries.Where(e => e.Pairs is null).ToArray();
        return entries.Select(entry =>
        {
            if (entry.Pairs is null)
            {
                return entry;
            }

            var first = Main(entry.Data);
            var second = entry.Data.Tracks[1].Lines;
            var forward = anchors.Select(a => Align(Main(a.Data), first).Count).DefaultIfEmpty().Max();
            var reverse = anchors.Select(a => Align(Main(a.Data), second).Count).DefaultIfEmpty().Max();
            if (reverse >= 2 && reverse > forward)
            {
                var originals = entry.Pairs.Values.ToHashSet();
                var raw = Main(entry.Original).Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToArray();
                return new Source(
                    new LyricDto
                {
                    Metadata = entry.Data.Metadata,
                    Tracks =
                    [
                        new LyricTrack { Type = LyricTrackType.Main, Lines = raw.Where(l => !originals.Contains(l)).ToArray() },
                        new LyricTrack { Type = LyricTrackType.Translation, Lines = raw.Where(originals.Contains).ToArray() }
                    ]
                },
                    entry.Original,
                    entry.Pairs.ToDictionary(p => p.Value, p => p.Key));
            }

            // Alternating plain text by itself is ambiguous. Require matching
            // originals from another source before interpreting it as translation.
            return !first.Any(l => l.Start.HasValue) && forward < 2
                ? new Source(entry.Original, entry.Original, null) : entry;
        }).ToArray();
    }

    private static int IndexOf(IReadOnlyList<LyricLine> lines, LyricLine value)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (ReferenceEquals(lines[i], value))
            {
                return i;
            }
        }

        return -1;
    }

    internal static IReadOnlyList<LyricTrack> SplitBilingual(IReadOnlyList<LyricLine> lines)
    {
        var nonEmpty = lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToArray();
        var groups = nonEmpty.Any(l => l.Start.HasValue)
            ? nonEmpty.GroupBy(l => l.Start).Select(g => g.ToArray()).ToArray()
            : nonEmpty.Chunk(2).ToArray();
        var pairs = groups.Where(g => g.Length == 2
            && !string.IsNullOrWhiteSpace(g[0].Text) && !string.IsNullOrWhiteSpace(g[1].Text)
            && Normalize(g[0].Text) != Normalize(g[1].Text)
            && !(g[0].Syllables.Count > 0 && g[1].Syllables.Count > 0)
            && !(g[0].ArtistIds.Count > 0 && g[1].ArtistIds.Count > 0 && !g[0].ArtistIds.Intersect(g[1].ArtistIds).Any())
            && !DifferentVoices(g[0].Text, g[1].Text)).ToArray();
        // Infer only a sustained two-row structure, never a language or script.
        // An independent source is used below to validate/reverse the original
        // column. Untimed pairs require that independent evidence.
        if (pairs.Length < 2 || (pairs.Length < 5 ? pairs.Length * 2 < groups.Length : pairs.Length * 3 < groups.Length))
        {
            return [new LyricTrack { Type = LyricTrackType.Main, Lines = lines }];
        }

        var translations = pairs.Select(g => g[1]).ToHashSet();
        return
        [
            new LyricTrack { Type = LyricTrackType.Main, Lines = nonEmpty.Where(l => !translations.Contains(l)).ToArray() },
            new LyricTrack { Type = LyricTrackType.Translation, Lines = nonEmpty.Where(translations.Contains).ToArray() }
        ];
    }

    internal static string FileKey(string name)
        => Normalize(FeaturedArtistRegex().Replace(TrackNumberRegex().Replace(name, string.Empty), string.Empty));

    // 0 = unsynced, 1 = synced, 2 = karaoke. File extensions do not determine quality.
    private static int Precision(IReadOnlyList<LyricLine> lines)
        => lines.Any(l => l.Syllables.Count > 0) ? 2 : lines.Any(l => l.Start.HasValue) ? 1 : 0;

    private static IReadOnlyList<LyricLine> Main(LyricDto source)
        => source.Tracks.FirstOrDefault(t => t.Type == LyricTrackType.Main)?.Lines ?? [];

    private static IReadOnlyList<LyricLine> Background(LyricDto source)
        => source.Tracks.FirstOrDefault(t => t.Type == LyricTrackType.Background)?.Lines ?? [];

    private static int[] BuildSourceMappings(LyricTrack otherTrack, IReadOnlyList<LyricLine> otherMain, Dictionary<LyricLine, LyricLine>? pairs)
    {
        var mappings = new int[otherTrack.Lines.Count];
        for (var i = 0; i < otherTrack.Lines.Count; i++)
        {
            var line = otherTrack.Lines[i];
            mappings[i] = pairs is not null && pairs.TryGetValue(line, out var original)
                ? IndexOf(otherMain, original)
                : FindLine(otherMain, line, otherTrack.Lines.Count == otherMain.Count ? i : -1);
        }

        return mappings;
    }

    private static int ResolveParentIndex(IReadOnlyList<LyricLine> main, Dictionary<string, int> mainIndexByKey, LyricLine line)
    {
        if (line.ParentKey is not null && mainIndexByKey.TryGetValue(line.ParentKey, out var parentIndex))
        {
            return parentIndex;
        }

        if (line.Start.HasValue)
        {
            for (var i = 0; i < main.Count; i++)
            {
                if (main[i].Start.HasValue && main[i].Start <= line.Start && (!main[i].End.HasValue || main[i].End >= line.Start))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static LyricTrack? FindMatchingUnlabelledTrack(
        List<LyricTrack> tracks,
        IReadOnlyList<LyricLine> main,
        LyricTrack otherTrack,
        int[] sourceMappings,
        Dictionary<int, LineSpan> alignment)
    {
        // Shared translation text can identify the same track even
        // when one source supplies no language tag. Never guess a
        // language from its alphabet alone.
        var texts = otherTrack.Lines.Select(l => Normalize(l.Text)).Where(t => t.Length >= 7).ToHashSet();
        if (texts.Count >= 2)
        {
            var exactMatching = tracks.Where(t => t.Type == otherTrack.Type
                && t.Lines.Count(l => texts.Contains(Normalize(l.Text))) >= 2).ToArray();
            if (exactMatching.Length == 1)
            {
                return exactMatching[0];
            }
        }

        var otherByMain = new Dictionary<int, string>();
        for (var i = 0; i < otherTrack.Lines.Count; i++)
        {
            var sourceIndex = sourceMappings[i];
            if (sourceIndex >= 0 && alignment.TryGetValue(sourceIndex, out var span) && span.Start == span.End)
            {
                otherByMain.TryAdd(span.Start, otherTrack.Lines[i].Text);
            }
        }

        if (otherByMain.Count < 3)
        {
            return null;
        }

        var lexicalMatching = new List<LyricTrack>();
        foreach (var candidate in tracks.Where(t => t.Type == otherTrack.Type))
        {
            var pairCount = 0;
            var overlapSum = 0.0;
            var candidateMain = new Dictionary<int, string>();
            for (var i = 0; i < candidate.Lines.Count; i++)
            {
                var line = candidate.Lines[i];
                if (line.ParentKey is not null)
                {
                    continue;
                }

                var mainIndex = FindLine(main, line, candidate.Lines.Count == main.Count ? i : -1);
                if (mainIndex >= 0)
                {
                    candidateMain.TryAdd(mainIndex, line.Text);
                }
            }

            foreach (var (mainIndex, otherText) in otherByMain)
            {
                if (!candidateMain.TryGetValue(mainIndex, out var existingText))
                {
                    continue;
                }

                var pairScore = AlignedCaptionOverlap(existingText, otherText);
                if (pairScore >= 0)
                {
                    pairCount++;
                    overlapSum += pairScore;
                }
            }

            if (pairCount >= 3)
            {
                var meanOverlap = overlapSum / pairCount;
                var threshold = pairCount >= 8 ? 0.18 : 0.25;
                if (meanOverlap >= threshold)
                {
                    lexicalMatching.Add(candidate);
                }
            }
        }

        return lexicalMatching.Count == 1 ? lexicalMatching[0] : null;
    }

    private static double AlignedCaptionOverlap(string left, string right)
    {
        var leftScript = DominantScript(left);
        var rightScript = DominantScript(right);
        if (leftScript == ScriptKind.Other || rightScript == ScriptKind.Other || leftScript != rightScript)
        {
            return -1;
        }

        if (leftScript == ScriptKind.Han)
        {
            var leftChars = left.EnumerateRunes().Where(IsHanRune).Select(r => r.Value).ToHashSet();
            var rightChars = right.EnumerateRunes().Where(IsHanRune).Select(r => r.Value).ToHashSet();
            if (leftChars.Count < 3 || rightChars.Count < 3)
            {
                return -1;
            }

            var shared = leftChars.Count(rightChars.Contains);
            return (2.0 * shared) / (leftChars.Count + rightChars.Count);
        }

        if (leftScript is ScriptKind.Kana or ScriptKind.Hangul)
        {
            var leftChars = Normalize(left).EnumerateRunes().Select(r => r.Value).ToHashSet();
            var rightChars = Normalize(right).EnumerateRunes().Select(r => r.Value).ToHashSet();
            if (leftChars.Count < 4 || rightChars.Count < 4)
            {
                return -1;
            }

            var shared = leftChars.Count(rightChars.Contains);
            return (2.0 * shared) / (leftChars.Count + rightChars.Count);
        }

        var leftWords = ExtractWords(left);
        var rightWords = ExtractWords(right);
        if (leftWords.Count < 2 || rightWords.Count < 2)
        {
            return -1;
        }

        var sharedWords = leftWords.Count(rightWords.Contains);
        return (2.0 * sharedWords) / (leftWords.Count + rightWords.Count);
    }

    private static HashSet<string> ExtractWords(string text)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var current = new StringBuilder();
        foreach (var rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                current.Append(Rune.ToLowerInvariant(rune));
            }
            else if (current.Length > 0)
            {
                if (current.Length >= 3)
                {
                    words.Add(current.ToString());
                }

                current.Clear();
            }
        }

        if (current.Length >= 3)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private static ScriptKind DominantScript(string text)
    {
        int han = 0, kana = 0, hangul = 0, latin = 0, cyrillic = 0, arabic = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var cp = rune.Value;
            if (IsHanRune(rune))
            {
                han++;
            }
            else if ((cp >= 0x3040 && cp <= 0x30FF) || (cp >= 0x31F0 && cp <= 0x31FF))
            {
                kana++;
            }
            else if ((cp >= 0xAC00 && cp <= 0xD7AF) || (cp >= 0x1100 && cp <= 0x11FF) || (cp >= 0x3130 && cp <= 0x318F))
            {
                hangul++;
            }
            else if ((cp >= 'A' && cp <= 'Z') || (cp >= 'a' && cp <= 'z') || (cp >= 0x00C0 && cp <= 0x024F))
            {
                latin++;
            }
            else if (cp >= 0x0400 && cp <= 0x04FF)
            {
                cyrillic++;
            }
            else if (cp >= 0x0600 && cp <= 0x06FF)
            {
                arabic++;
            }
        }

        if (kana >= 2)
        {
            return ScriptKind.Kana;
        }

        if (hangul >= 2)
        {
            return ScriptKind.Hangul;
        }

        if (han >= 2 && han >= latin)
        {
            return ScriptKind.Han;
        }

        if (latin >= 4 && latin >= cyrillic && latin >= arabic)
        {
            return ScriptKind.Latin;
        }

        if (cyrillic >= 4)
        {
            return ScriptKind.Cyrillic;
        }

        if (arabic >= 4)
        {
            return ScriptKind.Arabic;
        }

        return ScriptKind.Other;
    }

    private static bool IsHanRune(Rune rune)
    {
        var cp = rune.Value;
        return (cp >= 0x4E00 && cp <= 0x9FFF) || (cp >= 0x3400 && cp <= 0x4DBF) || (cp >= 0x20000 && cp <= 0x2A6DF);
    }

    private static bool TryExtractParenthesizedBackground(
        string secondaryOriginal,
        string primaryBackgroundText,
        string secondaryTranslation,
        out string mainTranslation,
        out string backgroundTranslation)
    {
        mainTranslation = string.Empty;
        backgroundTranslation = string.Empty;
        var normBg = Normalize(primaryBackgroundText);
        if (normBg.Length == 0)
        {
            return false;
        }

        foreach (var leading in new[] { false, true })
        {
            if (TtmlLyricParser.TrySplitEdgeParenthesizedBackground(secondaryOriginal, leading, out _, out var origBg)
                && Similarity(Normalize(origBg), normBg) > 0
                && TtmlLyricParser.TrySplitEdgeParenthesizedBackground(secondaryTranslation, leading, out var strippedMain, out var bgTrans))
            {
                mainTranslation = strippedMain;
                backgroundTranslation = bgTrans;
                return true;
            }
        }

        return false;
    }

    private static void TryMatchStandaloneBackground(
        IReadOnlyList<LyricLine> background,
        Dictionary<string, int> mainIndexByKey,
        HashSet<string> coveredBackground,
        Dictionary<LyricLine, (int ParentIndex, string Text)> backgroundAdditions,
        LyricLine secondaryOriginal,
        string secondaryTranslation)
    {
        if (background.Count == 0)
        {
            return;
        }

        var normOriginal = Normalize(secondaryOriginal.Text);
        if (normOriginal.Length == 0)
        {
            return;
        }

        var candidates = background
            .Where(bg => bg.SourceKey is not null
                && !coveredBackground.Contains(bg.SourceKey)
                && !backgroundAdditions.ContainsKey(bg)
                && Similarity(Normalize(bg.Text), normOriginal) > 0
                && (!secondaryOriginal.Start.HasValue || !bg.Start.HasValue
                    || Math.Abs(bg.Start.Value - secondaryOriginal.Start.Value) <= TimeSpan.TicksPerSecond * 2))
            .ToArray();
        if (candidates.Length != 1)
        {
            return;
        }

        var target = candidates[0];
        var parentIndex = target.ParentKey is not null && mainIndexByKey.TryGetValue(target.ParentKey, out var pi) ? pi : -1;
        var cleanedText = StripWrappingParens(secondaryTranslation);
        if (cleanedText.Length > 0 && parentIndex >= 0)
        {
            backgroundAdditions[target] = (parentIndex, cleanedText);
        }
    }

    private static string StripWrappingParens(string text)
    {
        var trimmed = text.Trim();
        while (trimmed.Length >= 2
            && trimmed[0] is '(' or '（'
            && trimmed[^1] is ')' or '）')
        {
            var inner = trimmed[1..^1].Trim();
            if (inner.Length == 0)
            {
                break;
            }

            trimmed = inner;
        }

        return trimmed;
    }

    private static bool SameLanguage(string? left, string? right)
    {
        static string Key(string? language)
        {
            var key = language?.ToLowerInvariant() ?? string.Empty;
            return key is "zh-cn" or "zh-sg" or "zh-hans-cn" ? "zh-hans" : key;
        }

        var a = Key(left);
        var b = Key(right);
        return a == b || (a.Length == 2 && b.StartsWith(a + "-", StringComparison.Ordinal))
            || (b.Length == 2 && a.StartsWith(b + "-", StringComparison.Ordinal));
    }

    private static int FindLine(IReadOnlyList<LyricLine> main, LyricLine line, int fallback)
    {
        // A background caption must never cover or be aligned to a main vocal slot.
        if (line.ParentKey is not null)
        {
            return -1;
        }

        if (line.SourceKey is not null)
        {
            var keyed = Enumerable.Range(0, main.Count).Where(i => main[i].SourceKey == line.SourceKey).ToArray();
            // Keys are local to a source. An unresolved/duplicate explicit reference
            // must not silently become a different caption just because its time matches.
            return keyed.Length == 1 ? keyed[0] : -1;
        }

        if (line.Start.HasValue)
        {
            var matches = Enumerable.Range(0, main.Count).Where(i => main[i].Start == line.Start).ToArray();
            if (line.ArtistIds.Count > 0)
            {
                matches = matches.Where(i => main[i].ArtistIds.ToHashSet().SetEquals(line.ArtistIds)).ToArray();
            }

            if (line.End.HasValue && matches.Any(i => main[i].End == line.End))
            {
                matches = matches.Where(i => main[i].End == line.End).ToArray();
            }

            if (matches.Length > 0)
            {
                return matches.Length == 1 ? matches[0] : matches.Contains(fallback) ? fallback : -1;
            }

            var overlapping = Enumerable.Range(0, main.Count)
                .Where(i => main[i].Start <= line.Start && main[i].End > line.Start
                    && (line.ArtistIds.Count == 0 || main[i].ArtistIds.ToHashSet().SetEquals(line.ArtistIds)))
                .ToArray();
            return overlapping.Length == 1 ? overlapping[0] : -1;
        }

        return fallback;
    }

    internal static Dictionary<int, int> Align(IReadOnlyList<LyricLine> primary, IReadOnlyList<LyricLine> secondary)
        => AlignGroups(primary, secondary, null).ToDictionary(pair => pair.Key, pair => pair.Value.Start);

    private static Dictionary<int, LineSpan> AlignGroups(
        IReadOnlyList<LyricLine> primary,
        IReadOnlyList<LyricLine> secondary,
        Dictionary<string, LyricLine[]>? backgroundsByParent)
    {
        if ((long)primary.Count * secondary.Count > 100_000)
        {
            return AlignSingles(primary, secondary).ToDictionary(pair => pair.Key, pair => new LineSpan(pair.Value, pair.Value));
        }

        var a = primary.Select(l => Normalize(l.Text)).ToArray();
        var aWithBg = new string?[primary.Count];
        if (backgroundsByParent is not null && backgroundsByParent.Count > 0)
        {
            for (var i = 0; i < primary.Count; i++)
            {
                var key = primary[i].SourceKey;
                if (key is not null && backgroundsByParent.TryGetValue(key, out var bgLines) && bgLines.Length > 0)
                {
                    aWithBg[i] = Normalize(primary[i].Text + " " + string.Join(' ', bgLines.Select(b => b.Text)));
                }
            }
        }

        var b = secondary.Select(l => Normalize(l.Text)).ToArray();
        var scores = new double[a.Length + 1, b.Length + 1];
        var choices = new (int A, int B)[a.Length + 1, b.Length + 1];
        var similarities = new Dictionary<(string, string), double>();
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                scores[i, j] = Math.Max(scores[i - 1, j], scores[i, j - 1]);
                choices[i, j] = scores[i - 1, j] >= scores[i, j - 1] ? (1, 0) : (0, 1);
                for (var p = 1; p <= Math.Min(3, i); p++)
                {
                    for (var s = 1; s <= Math.Min(3, j); s++)
                    {
                        // Only allow 1-to-N or N-to-1 line regroupings. N-to-M blobs
                        // collapse independent adjacent lines into one caption.
                        if (p > 1 && s > 1)
                        {
                            continue;
                        }

                        var left = string.Concat(a.AsSpan(i - p, p));
                        var right = string.Concat(b.AsSpan(j - s, s));
                        double similarity;
                        if (p == 1 && s == 1)
                        {
                            similarity = CachedSimilarity(similarities, left, right);
                            if (aWithBg[i - 1] is { } withBg)
                            {
                                similarity = Math.Max(similarity, CachedSimilarity(similarities, withBg, right));
                            }
                        }
                        else
                        {
                            if (!AllNonEmpty(a, i - p, p) || !AllNonEmpty(b, j - s, s))
                            {
                                continue;
                            }

                            similarity = CachedSimilarity(similarities, left, right);
                            if (similarity == 0)
                            {
                                continue;
                            }

                            // Every boundary line in a multi-line group must strictly
                            // improve the edit distance so minor typos never swallow
                            // unrelated adjacent lines.
                            if (!ImprovesBoundaryMatch(a, b, i, j, p, s, left, right))
                            {
                                continue;
                            }
                        }

                        if (similarity == 0)
                        {
                            continue;
                        }

                        var score = scores[i - p, j - s] + (similarity * (p + s) / 2) - (0.05 * (p + s - 2));
                        if (score > scores[i, j])
                        {
                            scores[i, j] = score;
                            choices[i, j] = (p, s);
                        }
                    }
                }
            }
        }

        var result = new Dictionary<int, LineSpan>();
        for (int i = a.Length, j = b.Length; i > 0 && j > 0;)
        {
            var (p, s) = choices[i, j];
            if (p > 0 && s > 0)
            {
                for (var k = j - s; k < j; k++)
                {
                    result[k] = new LineSpan(i - p, i - 1);
                }
            }

            i -= p;
            j -= s;
        }

        // Consistently aligned clocks can recover differently transcribed originals.
        // Require several textual anchors and a unique nearby slot between neighbors.
        var offsets = result.Where(pair => pair.Value.Start == pair.Value.End
                && primary[pair.Value.Start].Start.HasValue && secondary[pair.Key].Start.HasValue)
            .Select(pair => primary[pair.Value.Start].Start!.Value - secondary[pair.Key].Start!.Value).Order().ToArray();
        if (offsets.Length >= 3)
        {
            var median = offsets[offsets.Length / 2];
            var deviations = offsets.Select(value => Math.Abs(value - median)).Order().ToArray();
            var deviation = deviations[deviations.Length / 2];
            if (deviation <= TimeSpan.TicksPerMillisecond * 400)
            {
                var tolerance = (TimeSpan.TicksPerMillisecond * 350) + (2 * deviation);
                var occupied = result.Values.SelectMany(span => Enumerable.Range(span.Start, span.End - span.Start + 1)).ToHashSet();
                for (var j = 0; j < secondary.Count; j++)
                {
                    if (result.ContainsKey(j) || !secondary[j].Start.HasValue)
                    {
                        continue;
                    }

                    var before = result.Where(pair => pair.Key < j).OrderByDescending(pair => pair.Key).FirstOrDefault();
                    var after = result.Where(pair => pair.Key > j).OrderBy(pair => pair.Key).FirstOrDefault();
                    var lower = before.Equals(default(KeyValuePair<int, LineSpan>)) ? -1 : before.Value.End;
                    var upper = after.Equals(default(KeyValuePair<int, LineSpan>)) ? primary.Count : after.Value.Start;
                    var matches = Enumerable.Range(lower + 1, Math.Max(0, upper - lower - 1))
                        .Where(i => !occupied.Contains(i) && primary[i].Start.HasValue
                            && Math.Abs(primary[i].Start!.Value - secondary[j].Start!.Value - median) <= tolerance).ToArray();
                    if (matches.Length == 1)
                    {
                        result[j] = new LineSpan(matches[0], matches[0]);
                        occupied.Add(matches[0]);
                    }
                }
            }
        }

        return result;
    }

    private static double CachedSimilarity(Dictionary<(string, string), double> cache, string left, string right)
    {
        if (!cache.TryGetValue((left, right), out var similarity))
        {
            similarity = Similarity(left, right);
            cache[(left, right)] = similarity;
        }

        return similarity;
    }

    private static bool AllNonEmpty(string[] items, int start, int count)
    {
        for (var k = start; k < start + count; k++)
        {
            if (items[k].Length == 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ImprovesBoundaryMatch(string[] a, string[] b, int i, int j, int p, int s, string left, string right)
    {
        var maxLimit = (int)(Math.Max(left.Length, right.Length) * 0.22) + 1;
        var fullDistance = EditDistance(left, right, maxLimit);
        if (fullDistance > maxLimit)
        {
            return false;
        }

        if (p > 1)
        {
            var withoutFirst = string.Concat(a.AsSpan(i - p + 1, p - 1));
            var withoutLast = string.Concat(a.AsSpan(i - p, p - 1));
            return EditDistance(withoutFirst, right, fullDistance) > fullDistance
                && EditDistance(withoutLast, right, fullDistance) > fullDistance;
        }

        var rightWithoutFirst = string.Concat(b.AsSpan(j - s + 1, s - 1));
        var rightWithoutLast = string.Concat(b.AsSpan(j - s, s - 1));
        return EditDistance(left, rightWithoutFirst, fullDistance) > fullDistance
            && EditDistance(left, rightWithoutLast, fullDistance) > fullDistance;
    }

    private static Dictionary<int, int> AlignSingles(IReadOnlyList<LyricLine> primary, IReadOnlyList<LyricLine> secondary)
    {
        var a = primary.Select(l => Normalize(l.Text)).ToArray();
        var b = secondary.Select(l => Normalize(l.Text)).ToArray();
        var result = new Dictionary<int, int>();
        if ((long)a.Length * b.Length > 1_000_000)
        {
            // Bound memory and CPU on unexpectedly large inputs. Exact matches
            // still follow source order; unmatched text is never guessed.
            var position = 0;
            for (var j = 0; j < b.Length; j++)
            {
                var match = Array.FindIndex(a, position, text => text.Length > 0 && text == b[j]);
                if (match >= 0)
                {
                    result[j] = match;
                    position = match + 1;
                }
            }

            return result;
        }

        var scores = new double[a.Length + 1, b.Length + 1];
        var choices = new byte[a.Length + 1, b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var up = scores[i - 1, j];
                var left = scores[i, j - 1];
                scores[i, j] = Math.Max(up, left);
                choices[i, j] = up >= left ? (byte)1 : (byte)2;
                var similarity = Similarity(a[i - 1], b[j - 1]);
                if (similarity == 0)
                {
                    continue;
                }

                var match = scores[i - 1, j - 1] + similarity;
                if (match >= scores[i, j])
                {
                    scores[i, j] = match;
                    choices[i, j] = 3;
                }
            }
        }

        for (int i = a.Length, j = b.Length; i > 0 && j > 0;)
        {
            switch (choices[i, j])
            {
                case 3:
                    result[--j] = --i;
                    break;
                case 1:
                    i--;
                    break;
                default:
                    j--;
                    break;
            }
        }

        return result;
    }

    private static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        if (a == b)
        {
            return 1.05;
        }

        var longest = Math.Max(a.Length, b.Length);
        var limit = longest < 10 ? 1 : (int)(longest * 0.22);
        if (Math.Min(a.Length, b.Length) < 5 || longest > 512 || Math.Abs(a.Length - b.Length) > limit)
        {
            return 0;
        }

        var distance = EditDistance(a, b, limit);
        return distance <= limit ? 1 - (distance / (double)longest) : 0;
    }

    private static int EditDistance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit)
        {
            return limit + 1;
        }

        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var minimum = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                minimum = Math.Min(minimum, current[j]);
            }

            if (minimum > limit)
            {
                return limit + 1;
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    internal static string Normalize(string text)
    {
        var normalized = VoicePrefixRegex().Replace(text, string.Empty).Normalize(NormalizationForm.FormKC);
        var result = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                result.Append(Rune.ToLowerInvariant(rune));
            }
        }

        return result.ToString();
    }

    private static bool DifferentVoices(string left, string right)
    {
        var first = VoicePrefixRegex().Match(left);
        var second = VoicePrefixRegex().Match(right);
        return first.Success && second.Success && !first.Value.Trim().Equals(second.Value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\s*v\d+\s*:\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VoicePrefixRegex();

    [GeneratedRegex(@"^\s*\d{1,3}(?:[-.]\d{1,3})?[. _-]+", RegexOptions.CultureInvariant)]
    private static partial Regex TrackNumberRegex();

    [GeneratedRegex(@"\s*[\(\[]feat\.?\s+[^\)\]]+[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturedArtistRegex();

    private enum ScriptKind
    {
        Other,
        Han,
        Kana,
        Hangul,
        Latin,
        Cyrillic,
        Arabic
    }

    private readonly record struct LineSpan(int Start, int End);

    private sealed record Source(LyricDto Data, LyricDto Original, Dictionary<LyricLine, LyricLine>? Pairs);
}
