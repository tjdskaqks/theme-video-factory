using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Episodes;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Storyboards;

public static class StoryboardBuilder
{
    public static async Task<StoryboardBuildResult> BuildAndWriteAsync(
        EpisodeDraft draft,
        ThemeManifest theme,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        var fullOutDir = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullOutDir);

        var shortsDoc = BuildFormatDocument(
            draft,
            theme,
            format: "shorts",
            spec: theme.Outputs.Shorts,
            sourceCuts: draft.ShortsCuts,
            enforceDynamicRule: false);

        var longformDoc = BuildFormatDocument(
            draft,
            theme,
            format: "longform",
            spec: theme.Outputs.Longform,
            sourceCuts: draft.LongformCuts,
            enforceDynamicRule: true);

        var shortsJsonPath = Path.Combine(fullOutDir, "shorts-storyboard.json");
        var longformJsonPath = Path.Combine(fullOutDir, "longform-storyboard.json");

        await File.WriteAllTextAsync(
            shortsJsonPath,
            JsonSerializer.Serialize(shortsDoc, StoryboardJsonContext.Default.StoryboardDocument),
            Encoding.UTF8,
            cancellationToken);

        await File.WriteAllTextAsync(
            longformJsonPath,
            JsonSerializer.Serialize(longformDoc, StoryboardJsonContext.Default.StoryboardDocument),
            Encoding.UTF8,
            cancellationToken);

        var hfShortsDir = Path.Combine(fullOutDir, "hyperframes-shorts");
        var hfLongDir = Path.Combine(fullOutDir, "hyperframes-longform");
        Directory.CreateDirectory(hfShortsDir);
        Directory.CreateDirectory(hfLongDir);

        var templateHtml = await LoadPrimaryTemplateAsync(theme, cancellationToken);
        var hfShortsPath = Path.Combine(hfShortsDir, "index.html");
        var hfLongPath = Path.Combine(hfLongDir, "index.html");

        await File.WriteAllTextAsync(
            hfShortsPath,
            ComposeHyperFramesHtml(templateHtml, shortsDoc),
            Encoding.UTF8,
            cancellationToken);

        await File.WriteAllTextAsync(
            hfLongPath,
            ComposeHyperFramesHtml(templateHtml, longformDoc),
            Encoding.UTF8,
            cancellationToken);

        var remotionDir = Path.Combine(fullOutDir, "remotion-charts");
        Directory.CreateDirectory(remotionDir);
        var remotionPropsPath = Path.Combine(remotionDir, "props.json");
        var remotionDoc = BuildRemotionProps(draft, theme, longformDoc);

        await File.WriteAllTextAsync(
            remotionPropsPath,
            JsonSerializer.Serialize(remotionDoc, StoryboardJsonContext.Default.RemotionChartPropsDocument),
            Encoding.UTF8,
            cancellationToken);

        var blogPath = Path.Combine(fullOutDir, "blog-post.md");
        var blogMd = ComposeBlogMarkdown(draft, theme, longformDoc);
        await File.WriteAllTextAsync(blogPath, blogMd, Encoding.UTF8, cancellationToken);

        return new StoryboardBuildResult(
            IsSuccess: true,
            OutputDirectory: fullOutDir,
            ShortsStoryboardPath: shortsJsonPath,
            LongformStoryboardPath: longformJsonPath,
            HyperFramesShortsHtmlPath: hfShortsPath,
            HyperFramesLongformHtmlPath: hfLongPath,
            RemotionChartPropsPath: remotionPropsPath,
            BlogMarkdownPath: blogPath,
            Errors: []);
    }

    private static StoryboardDocument BuildFormatDocument(
        EpisodeDraft draft,
        ThemeManifest theme,
        string format,
        VideoFormatSpec spec,
        IReadOnlyList<ScriptCutDraft> sourceCuts,
        bool enforceDynamicRule)
    {
        var (width, height) = ParseAspectRatio(spec.AspectRatio);
        var cuts = new List<StoryboardCut>(sourceCuts.Count);
        var cursorSec = 0;
        var consecutiveStills = 0;
        var dynamicCount = 0;

        for (var i = 0; i < sourceCuts.Count; i++)
        {
            var raw = sourceCuts[i];
            var visual = raw.VisualKind;

            if (enforceDynamicRule)
            {
                if (string.Equals(visual, "archival-still", StringComparison.OrdinalIgnoreCase))
                {
                    consecutiveStills++;
                    if (consecutiveStills >= 3)
                    {
                        visual = "gsap-code-motion";
                        consecutiveStills = 0;
                    }
                }
                else
                {
                    consecutiveStills = 0;
                }

                if (!string.Equals(visual, "archival-still", StringComparison.OrdinalIgnoreCase))
                {
                    dynamicCount++;
                }
            }

            var engine = RouteEngine(visual, theme.Rendering);
            var narration = i == 0 ? draft.ApprovedHook : raw.NarrationText;
            var duration = Math.Max(4, raw.EstimatedDurationSec);

            cuts.Add(new StoryboardCut(
                Index: i + 1,
                Role: raw.Role,
                VisualKind: visual,
                RenderEngine: engine,
                NarrationText: narration,
                StartSec: cursorSec,
                DurationSec: duration,
                AssetKey: raw.AssetKey,
                Attribution: raw.Attribution,
                AssetLocalPath: raw.AssetLocalPath));

            cursorSec += duration;
        }

        if (enforceDynamicRule && dynamicCount < 4)
        {
            for (var i = 0; i < cuts.Count && dynamicCount < 4; i++)
            {
                if (string.Equals(cuts[i].VisualKind, "archival-still", StringComparison.OrdinalIgnoreCase))
                {
                    const string promoted = "gsap-architecture-diagram";
                    cuts[i] = cuts[i] with
                    {
                        VisualKind = promoted,
                        RenderEngine = RouteEngine(promoted, theme.Rendering)
                    };
                    dynamicCount++;
                }
            }
        }

        LongformBridgeCta? bridgeCta = string.Equals(format, "shorts", StringComparison.OrdinalIgnoreCase)
            ? new LongformBridgeCta(
                TargetEpisodeId: draft.EpisodeId,
                TargetFormat: "longform-16x9",
                TargetDurationRange: "8-12min",
                CtaHeadline: $"본편 12컷 롱폼({draft.Topic}) 바로 보기 ▼",
                CliffhangerQuestion: $"'{draft.Topic}'의 핵심 트레이드오프와 원천 데이터 검증 결과는 본편에서 이어집니다.")
            : null;

        return new StoryboardDocument(
            SchemaId: "theme-video-factory/storyboard/v1",
            EpisodeId: draft.EpisodeId,
            ThemeId: theme.Id,
            Topic: draft.Topic,
            Format: format,
            AspectRatio: spec.AspectRatio,
            Width: width,
            Height: height,
            TotalDurationSec: cursorSec,
            PrimaryEngine: theme.Rendering.PrimaryEngine,
            ChartSceneEngine: theme.Rendering.ChartSceneEngine,
            TtsProvider: theme.Audio.TtsProvider,
            WordAligner: theme.Audio.WordAligner,
            ApprovedHook: draft.ApprovedHook,
            Cuts: cuts,
            LongformBridgeCta: bridgeCta);
    }

    private static string RouteEngine(string visualKind, RenderingSpec rendering)
    {
        if (string.Equals(visualKind, "remotion-chart", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(visualKind, "remotion-timeline", StringComparison.OrdinalIgnoreCase))
        {
            return rendering.ChartSceneEngine;
        }

        return rendering.PrimaryEngine;
    }

    private static (int Width, int Height) ParseAspectRatio(string aspectRatio) =>
        aspectRatio switch
        {
            "9:16" => (1080, 1920),
            "16:9" => (1920, 1080),
            "1:1" => (1080, 1080),
            _ => (1920, 1080)
        };

    private static async Task<string> LoadPrimaryTemplateAsync(ThemeManifest theme, CancellationToken cancellationToken)
    {
        var templatesPath = Path.GetFullPath(Path.Combine(theme.ThemeDirectory, theme.Rendering.TemplatesDir));
        if (Directory.Exists(templatesPath))
        {
            var firstHtml = Directory.EnumerateFiles(templatesPath, "*.html", SearchOption.AllDirectories)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (firstHtml is not null)
            {
                return await File.ReadAllTextAsync(firstHtml, cancellationToken);
            }
        }

        return """
            <!DOCTYPE html>
            <html lang="ko">
            <head><meta charset="UTF-8" /><title>{{title}}</title></head>
            <body>
              <div class="stage" data-engine="hyperframes">
                <div class="content">{{body}}</div>
                <div class="caption">{{caption}}</div>
                <div class="attribution">{{attribution}}</div>
              </div>
              <script>window.__HF_TIMELINE__ = { engine: "gsap", deterministic: true, durationSec: {{durationSec}} };</script>
            </body>
            </html>
            """;
    }

    private static string ComposeHyperFramesHtml(string templateHtml, StoryboardDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"<section data-hyperframes-format=\"{WebUtility.HtmlEncode(doc.Format)}\" data-width=\"{doc.Width}\" data-height=\"{doc.Height}\">");

        foreach (var cut in doc.Cuts)
        {
            if (!string.Equals(cut.RenderEngine, "hyperframes", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sb.AppendLine(
                $"  <article class=\"hf-cut\" data-cut=\"{cut.Index}\" data-role=\"{WebUtility.HtmlEncode(cut.Role)}\" data-visual=\"{WebUtility.HtmlEncode(cut.VisualKind)}\" data-start=\"{cut.StartSec}\" data-duration=\"{cut.DurationSec}\">");
            sb.AppendLine($"    <p>{WebUtility.HtmlEncode(cut.NarrationText)}</p>");
            if (!string.IsNullOrWhiteSpace(cut.Attribution))
            {
                sb.AppendLine($"    <small class=\"cut-attribution\">{WebUtility.HtmlEncode(cut.Attribution)}</small>");
            }

            sb.AppendLine("  </article>");
        }

        if (doc.LongformBridgeCta is not null)
        {
            sb.AppendLine($"  <aside class=\"longform-bridge-cta\" data-cta-target=\"related-longform-video\" data-episode=\"{WebUtility.HtmlEncode(doc.LongformBridgeCta.TargetEpisodeId)}\">");
            sb.AppendLine($"    <strong>{WebUtility.HtmlEncode(doc.LongformBridgeCta.CtaHeadline)}</strong>");
            sb.AppendLine($"    <span>{WebUtility.HtmlEncode(doc.LongformBridgeCta.CliffhangerQuestion)} ({WebUtility.HtmlEncode(doc.LongformBridgeCta.TargetDurationRange)})</span>");
            sb.AppendLine("  </aside>");
        }

        sb.AppendLine("</section>");

        var uniqueAttributions = doc.Cuts
            .Select(static c => c.Attribution)
            .Where(static a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var attributionSummary = uniqueAttributions.Length > 0
            ? string.Join(" | ", uniqueAttributions)
            : "Original Motion Graphics";

        return templateHtml
            .Replace("{{title}}", WebUtility.HtmlEncode($"{doc.Topic} ({doc.Format})"), StringComparison.Ordinal)
            .Replace("{{body}}", sb.ToString(), StringComparison.Ordinal)
            .Replace("{{caption}}", WebUtility.HtmlEncode(doc.ApprovedHook), StringComparison.Ordinal)
            .Replace("{{attribution}}", WebUtility.HtmlEncode(attributionSummary), StringComparison.Ordinal)
            .Replace("{{durationSec}}", doc.TotalDurationSec.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static RemotionChartPropsDocument BuildRemotionProps(
        EpisodeDraft draft,
        ThemeManifest theme,
        StoryboardDocument longformDoc)
    {
        var remotionScenes = longformDoc.Cuts
            .Where(static c => string.Equals(c.RenderEngine, "remotion", StringComparison.OrdinalIgnoreCase))
            .Select(static c => new RemotionChartSceneItem(
                CutIndex: c.Index,
                Role: c.Role,
                VisualKind: c.VisualKind,
                StartSec: c.StartSec,
                DurationSec: c.DurationSec,
                Headline: $"Cut {c.Index:D2}: {c.Role}",
                NarrationText: c.NarrationText))
            .ToArray();

        var cpuCapPercent = Math.Clamp(theme.Rendering.MaxCpuConcurrencyPercent, 1, 50);
        var workers = Math.Max(1, (int)Math.Floor(Environment.ProcessorCount * (cpuCapPercent / 100.0)));
        var compositionId = $"{theme.Id}-charts";

        // Remotion v4.0.544~548 compliant CLI hint: uses --output and --concurrency, omits removed --quality flag.
        var commandHint = $"npx remotion render src/index.ts {compositionId} --props=./remotion-charts/props.json --output=./remotion-charts/charts.mp4 --concurrency={workers} --browser-args=\"--disable-gpu-sandbox\"";

        return new RemotionChartPropsDocument(
            SchemaId: "remotion-chart-props/v1",
            EpisodeId: draft.EpisodeId,
            ThemeId: theme.Id,
            CompositionId: compositionId,
            Fps: 30,
            Width: longformDoc.Width,
            Height: longformDoc.Height,
            MaxCpuConcurrencyPercent: cpuCapPercent,
            RecommendedWorkers: workers,
            RenderCommandHint: commandHint,
            Scenes: remotionScenes);
    }

    private static string ComposeBlogMarkdown(EpisodeDraft draft, ThemeManifest theme, StoryboardDocument longformDoc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {draft.Topic}");
        sb.AppendLine();
        sb.AppendLine($"> **테마**: {theme.DisplayName} (`{theme.Id}`) · **화자 페르소나**: {theme.Persona.NarratorRole}");
        sb.AppendLine();
        sb.AppendLine("## 오프닝 훅 (Human Approved)");
        sb.AppendLine(draft.ApprovedHook);
        sb.AppendLine();
        sb.AppendLine("## 제작자 고유 비평 및 해설 (Editorial Commentary)");
        sb.AppendLine(draft.EditorialCommentary);
        sb.AppendLine();
        sb.AppendLine("## 12컷 본편 구성");
        sb.AppendLine();

        foreach (var cut in longformDoc.Cuts)
        {
            sb.AppendLine($"### Cut {cut.Index:D2}. {cut.Role} (`{cut.RenderEngine}` / `{cut.VisualKind}`, {cut.StartSec}s~{cut.StartSec + cut.DurationSec}s)");
            sb.AppendLine(cut.NarrationText);
            if (!string.IsNullOrWhiteSpace(cut.Attribution))
            {
                sb.AppendLine($"- *자료 출처*: {cut.Attribution}");
            }

            sb.AppendLine();
        }

        sb.AppendLine("## 자료 출처 및 라이선스 표기");
        sb.AppendLine();

        var seenAttributions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in draft.SourceAssets)
        {
            var line = string.IsNullOrWhiteSpace(asset.Attribution)
                ? $"- {asset.Title} ({asset.CreatorOrInstitution}, `{asset.NormalizedLicense}`) — {asset.SourceUrl}"
                : $"- {asset.Attribution} — {asset.SourceUrl}";

            if (seenAttributions.Add(line))
            {
                sb.AppendLine(line);
            }
        }

        if (seenAttributions.Count == 0)
        {
            sb.AppendLine("- 자체 제작 코드 모션그래픽 및 텍스트 분석 자료 (`owned-original`)");
        }

        return sb.ToString();
    }
}
