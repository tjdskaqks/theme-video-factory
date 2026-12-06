using System.Globalization;
using System.Text;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Captions;
using ThemeVideoFactory.Core.Storyboards;

namespace ThemeVideoFactory.Core.Rendering;

public static class VisualOverlayComposer
{
    public static string BuildAssOverlay(
        StoryboardDocument storyboard,
        StoryboardAudioManifest audioManifest,
        AlignedCaptionsDocument? alignedCaptions = null)
    {
        ArgumentNullException.ThrowIfNull(storyboard);
        ArgumentNullException.ThrowIfNull(audioManifest);

        var isVertical = storyboard.Height > storyboard.Width;
        var width = storyboard.Width;
        var height = storyboard.Height;
        var isCinematicArt = string.Equals(storyboard.ThemeId, "art-history", StringComparison.OrdinalIgnoreCase);
        var isStoryAnime = string.Equals(storyboard.ThemeId, "story-anime", StringComparison.OrdinalIgnoreCase);
        var useWarmCinemaPalette = isCinematicArt || isStoryAnime;

        var titleFont = useWarmCinemaPalette ? "Noto Serif KR" : "Noto Sans KR";
        var bodyFont = "Noto Sans KR";
        var accentColorAss = useWarmCinemaPalette ? "&H006FD3F5" : "&H00F8BD38"; // Warm Gold (#f5d36f) vs Electric Cyan (#38bdf8)
        var highlightColorTag = useWarmCinemaPalette ? @"{\c&H006FD3F5&}" : @"{\c&H00F8BD38&}";
        const string whiteColorTag = @"{\c&H00FFFFFF&}";

        var kickerSize = isVertical ? 28 : 24;
        var titleSize = isVertical ? 60 : 54;
        var cardSize = isVertical ? 44 : 38;
        var subSize = isVertical ? 54 : 46;
        var ctaSize = isVertical ? 38 : 34;
        var marginLR = isVertical ? 84 : 130;

        // YouTube Shorts safe zone: keep captions & CTA well above bottom 22% UI overlay (~420px on 1920h)
        var subMarginV = isVertical ? 360 : 96;
        var ctaMarginV = isVertical ? 250 : 32;

        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {width}");
        sb.AppendLine($"PlayResY: {height}");
        sb.AppendLine("WrapStyle: 2");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");

        // Minimal editorial kicker (centered top, clean letter spacing, no debug tokens)
        sb.AppendLine(FormattableString.Invariant(
            $"Style: Kicker,{bodyFont},{kickerSize},{accentColorAss},&H000000FF,&H000B0F17,&H00000000,-1,0,0,0,100,100,4,0,1,2,1,8,{marginLR},{marginLR},{(isVertical ? 128 : 54)},1"));

        // Editorial main title (Serif for Art, Sans for Tech/Urban)
        sb.AppendLine(FormattableString.Invariant(
            $"Style: TopicTitle,{titleFont},{titleSize},&H00FFFFFF,&H000000FF,&H00090D14,&H00000000,-1,0,0,0,100,100,0,0,1,3,3,8,{marginLR},{marginLR},{(isVertical ? 186 : 102)},1"));

        // Editorial card text for non-image (tech/diagram) cuts only
        sb.AppendLine(FormattableString.Invariant(
            $"Style: CardBody,{bodyFont},{cardSize},&H00F8FAFC,&H000000FF,&H000F172A,&H00000000,-1,0,0,0,100,100,0,0,1,2,2,5,{marginLR + 36},{marginLR + 36},0,1"));

        // Dynamic word-highlighted Shorts/Longform subtitle (crisp thick outline + soft shadow, no bulky black box)
        sb.AppendLine(FormattableString.Invariant(
            $"Style: DynamicSub,{bodyFont},{subSize},&H00FFFFFF,&H000000FF,&H000A0E16,&H80000000,-1,0,0,0,100,100,0,0,1,5,3,2,{marginLR},{marginLR},{subMarginV},1"));

        // Sleek CTA pill for shorts -> longform bridge (only final cut)
        sb.AppendLine(FormattableString.Invariant(
            $"Style: CtaBanner,{bodyFont},{ctaSize},&H000F172A,&H000000FF,{accentColorAss},&HFF6FD3F5,-1,0,0,0,100,100,1,0,3,14,0,2,{marginLR},{marginLR},{ctaMarginV},1"));

        // Subtle museum/archive credit line
        sb.AppendLine(FormattableString.Invariant(
            $"Style: Credit,{bodyFont},20,&H35E2E8F0,&H000000FF,&H000B0F17,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,{marginLR},{marginLR},{(isVertical ? 168 : 26)},1"));

        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        var audioByIndex = audioManifest.Cuts.ToDictionary(static c => c.CutIndex);
        var captionByIndex = alignedCaptions?.Cuts.ToDictionary(static c => c.CutIndex);
        var cursor = 0.0;
        var totalCuts = storyboard.Cuts.Count;

        var kickerLabel = GetEditorialKicker(storyboard.ThemeId);
        var wrappedTopic = WrapKoreanText(storyboard.Topic, isVertical ? 15 : 26);

        for (var i = 0; i < totalCuts; i++)
        {
            var cut = storyboard.Cuts[i];
            var duration = audioByIndex.TryGetValue(cut.Index, out var entry) && entry.DurationSec > 0
                ? entry.DurationSec
                : Math.Max(1.0, cut.DurationSec);

            var start = cursor;
            var end = cursor + duration;
            var startTs = FormatAssTime(start);
            var endTs = FormatAssTime(end);

            var chapterLabel = isStoryAnime
                ? $"SCENE {i + 1:D2}"
                : FormatEditorialChapter(cut.Role, i + 1, totalCuts);
            sb.AppendLine($"Dialogue: 1,{startTs},{endTs},Kicker,,0,0,0,,{{\\fad(220,160)}}{EscapeAss($"{kickerLabel}  ·  {chapterLabel}")}");
            sb.AppendLine($"Dialogue: 1,{startTs},{endTs},TopicTitle,,0,0,0,,{{\\fad(240,160)}}{EscapeAss(wrappedTopic)}");

            if (!HasRenderableImage(cut.AssetLocalPath))
            {
                var cleanExcerpt = TrimCardExcerpt(cut.NarrationText, isVertical ? 64 : 90);
                var wrappedCard = WrapKoreanText(cleanExcerpt, isVertical ? 16 : 28);
                sb.AppendLine($"Dialogue: 1,{startTs},{endTs},CardBody,,0,0,0,,{{\\fad(250,180)}}{EscapeAss(wrappedCard)}");
            }

            // Word-level dynamic highlighted phrase subtitles (3-4 words per beat, active word highlighted)
            var words = ResolveCutWords(cut, start, end, captionByIndex);
            AppendDynamicHighlightedSubtitles(sb, words, isVertical ? 4 : 6, highlightColorTag, whiteColorTag);

            if (storyboard.LongformBridgeCta is not null && i == totalCuts - 1)
            {
                var ctaText = $"  본편 12컷에서 전체 이야기 보기 ▸  ";
                sb.AppendLine($"Dialogue: 3,{startTs},{endTs},CtaBanner,,0,0,0,,{{\\fad(250,150)}}{EscapeAss(ctaText)}");
            }

            if (!string.IsNullOrWhiteSpace(cut.Attribution))
            {
                sb.AppendLine($"Dialogue: 1,{startTs},{endTs},Credit,,0,0,0,,{EscapeAss(cut.Attribution)}");
            }

            cursor = end;
        }

        return sb.ToString();
    }

    public static bool HasRenderableImage(string? localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
        {
            return false;
        }

        var ext = Path.GetExtension(localPath);
        return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<WordTimestamp> ResolveCutWords(
        StoryboardCut cut,
        double cutStart,
        double cutEnd,
        Dictionary<int, AlignedCutCaption>? captionByIndex)
    {
        if (captionByIndex is not null &&
            captionByIndex.TryGetValue(cut.Index, out var aligned) &&
            aligned.Words.Count > 0)
        {
            return aligned.Words;
        }

        var tokens = (cut.NarrationText ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            return [];
        }

        var totalWeight = tokens.Sum(static t => Math.Max(1, t.Length));
        var duration = Math.Max(0.25, cutEnd - cutStart);
        var list = new List<WordTimestamp>(tokens.Length);
        var cursor = cutStart;

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var slice = i == tokens.Length - 1
                ? Math.Max(0.05, cutEnd - cursor)
                : duration * (Math.Max(1, token.Length) / (double)totalWeight);
            var end = i == tokens.Length - 1 ? cutEnd : Math.Min(cutEnd, cursor + slice);
            list.Add(new WordTimestamp(token, cursor, end));
            cursor = end;
        }

        return list;
    }

    private static void AppendDynamicHighlightedSubtitles(
        StringBuilder sb,
        IReadOnlyList<WordTimestamp> words,
        int wordsPerPhrase,
        string highlightColorTag,
        string normalColorTag)
    {
        for (var groupStart = 0; groupStart < words.Count; groupStart += wordsPerPhrase)
        {
            var groupCount = Math.Min(wordsPerPhrase, words.Count - groupStart);
            for (var activeOffset = 0; activeOffset < groupCount; activeOffset++)
            {
                var activeWord = words[groupStart + activeOffset];
                var startTs = FormatAssTime(activeWord.StartSec);
                var endTs = FormatAssTime(Math.Max(activeWord.StartSec + 0.08, activeWord.EndSec));

                var line = new StringBuilder();
                for (var j = 0; j < groupCount; j++)
                {
                    if (j > 0)
                    {
                        line.Append(' ');
                    }

                    var tokenText = EscapeAss(words[groupStart + j].Word);
                    if (j == activeOffset)
                    {
                        line.Append(highlightColorTag).Append(tokenText).Append(normalColorTag);
                    }
                    else
                    {
                        line.Append(tokenText);
                    }
                }

                sb.AppendLine($"Dialogue: 2,{startTs},{endTs},DynamicSub,,0,0,0,,{line}");
            }
        }
    }

    private static string GetEditorialKicker(string themeId) =>
        themeId.ToLowerInvariant() switch
        {
            "art-history" => "ART ARCHIVE",
            "story-anime" => "SHORT FILM",
            "it-deepdive" => "SYSTEM DEEPDIVE",
            "urban-engineering" => "URBAN ENGINEERING",
            _ => themeId.ToUpperInvariant()
        };

    private static string FormatEditorialChapter(string role, int index, int total) =>
        role.ToLowerInvariant() switch
        {
            "opening-hook" => "PROLOGUE",
            "core-claim" => "KEY INSIGHT",
            "visual-proof" => "VISUAL EVIDENCE",
            "key-metric" => "DATA POINT",
            "longform-cta" => "FULL STORY",
            "editorial-commentary" => "PERSPECTIVE",
            _ => $"PART {index:D2}/{total:D2}"
        };

    private static string TrimCardExcerpt(string text, int maxChars)
    {
        var clean = (text ?? string.Empty).Trim();
        return clean.Length <= maxChars ? clean : clean[..maxChars].TrimEnd() + "…";
    }

    private static string WrapKoreanText(string text, int maxCharsPerLine)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxCharsPerLine)
        {
            return text;
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        var lineLen = 0;

        foreach (var word in words)
        {
            if (lineLen > 0 && lineLen + 1 + word.Length > maxCharsPerLine)
            {
                sb.Append(@"\N");
                lineLen = 0;
            }
            else if (lineLen > 0)
            {
                sb.Append(' ');
                lineLen++;
            }

            sb.Append(word);
            lineLen += word.Length;
        }

        return sb.ToString();
    }

    private static string EscapeAss(string text)
        => text
            .Replace("{", "｛", StringComparison.Ordinal)
            .Replace("}", "｝", StringComparison.Ordinal)
            .Replace("\r\n", @"\N", StringComparison.Ordinal)
            .Replace("\n", @"\N", StringComparison.Ordinal);

    private static string FormatAssTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
        var centiseconds = ts.Milliseconds / 10;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}.{centiseconds:D2}");
    }
}
