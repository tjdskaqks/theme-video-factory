using System.Text.Json;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Episodes;

public sealed record StoryboardBuildResult(
    bool IsSuccess,
    string? OutputDirectory,
    string? ShortsStoryboardPath,
    string? LongformStoryboardPath,
    string? HyperFramesShortsHtmlPath,
    string? HyperFramesLongformHtmlPath,
    string? RemotionChartPropsPath,
    string? BlogMarkdownPath,
    IReadOnlyList<string> Errors);

public sealed class TemplateNarrativeGenerator : INarrativeGenerator
{
    public static (HookArchetype Archetype, string HookText) BuildRotatedHook(ThemeManifest theme, string topic, int sequenceIndex)
    {
        var slot = Math.Abs(sequenceIndex) % 4;
        return slot switch
        {
            0 => (HookArchetype.CounterIntuitiveQuestion,
                $"[{theme.DisplayName}] 대부분이 당연하게 여기는 '{topic}', 정작 {theme.Persona.EditorialAngle} 기준으로 따져보면 왜 정반대 결론이 나올까요?"),
            1 => (HookArchetype.IncidentOrFailureFirst,
                $"[{theme.DisplayName}] '{topic}'에서 현장이 가장 먼저 무너지는 병목 지점은 교과서가 말하지 않는 단 하나의 제약에서 시작됩니다."),
            2 => (HookArchetype.SystemParadox,
                $"[{theme.DisplayName}] '{topic}'을 해결하려고 도입한 구조가 오히려 새로운 역설을 만든 이유를 {theme.Persona.NarratorRole}의 시선으로 해부합니다."),
            _ => (HookArchetype.TradeoffExpose,
                $"[{theme.DisplayName}] '{topic}' 뒤에 숨겨진 비용과 성능의 트레이드오프, 실제 수치와 원천 기록을 나란히 놓고 검증해 보겠습니다.")
        };
    }

    private static int ComputeDeterministicSlot(string themeId, string topic)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var ch in themeId)
            {
                hash = (hash ^ ch) * 16777619u;
            }

            foreach (var ch in topic)
            {
                hash = (hash ^ ch) * 16777619u;
            }

            return (int)(hash % 4u);
        }
    }
    private static readonly string[] LongformVisualPattern =
    [
        "gsap-code-motion",
        "archival-still",
        "gsap-architecture-diagram",
        "archival-still",
        "remotion-timeline",
        "archival-still",
        "gsap-code-motion",
        "remotion-chart",
        "archival-still",
        "gsap-architecture-diagram",
        "remotion-chart",
        "gsap-code-motion"
    ];

    private static readonly string[] LongformCutRoles =
    [
        "opening-hook",
        "historical-context",
        "structural-breakdown",
        "primary-evidence",
        "chronology-shift",
        "hidden-contradiction",
        "mechanism-deepdive",
        "quantitative-proof",
        "counter-perspective",
        "editorial-commentary",
        "impact-comparison",
        "closing-synthesis"
    ];

    private static readonly string[] ShortsVisualPattern =
    [
        "gsap-code-motion",
        "archival-still",
        "gsap-architecture-diagram",
        "remotion-chart",
        "gsap-code-motion"
    ];

    private static readonly string[] ShortsCutRoles =
    [
        "opening-hook",
        "core-claim",
        "visual-proof",
        "key-metric",
        "longform-cta"
    ];

    public Task<GeneratedNarrative> GenerateAsync(
        ThemeManifest theme,
        string topic,
        string promptTemplate,
        IReadOnlyList<StoredAsset> assets,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var firstAsset = assets.Count > 0 ? assets[0] : null;
        var (hookArchetype, suggestedHook) = BuildRotatedHook(theme, topic, ComputeDeterministicSlot(theme.Id, topic));

        var shortsCount = Math.Max(1, theme.Outputs.Shorts.TargetCuts);
        var shortsBudget = Math.Min(58, Math.Max(15, theme.Outputs.Shorts.TargetDurationSec));
        var shortsPerCut = Math.Max(4, shortsBudget / shortsCount);
        var shortsCuts = new List<ScriptCutDraft>(shortsCount);

        for (var i = 0; i < shortsCount; i++)
        {
            var asset = assets.Count > 0 ? assets[i % assets.Count] : null;
            var role = ShortsCutRoles[i % ShortsCutRoles.Length];
            var visual = ShortsVisualPattern[i % ShortsVisualPattern.Length];
            var duration = i == shortsCount - 1
                ? Math.Max(4, shortsBudget - (shortsPerCut * (shortsCount - 1)))
                : shortsPerCut;

            var narration = i switch
            {
                0 => suggestedHook,
                1 => $"겉으로 보기엔 단순해 보이지만, 실제로는 {theme.Persona.EditorialAngle}이라는 결정적인 배경이 작동하고 있었습니다.",
                2 => asset is not null
                    ? $"지금 보시는 원천 기록이 바로 그 결정적 증거입니다. 작은 디테일 하나가 흐름 전체를 바꿔 놓았죠."
                    : $"핵심 구조를 들여다보면, 우리가 흔히 놓치는 단 하나의 제약 조건이 모든 결과를 가릅니다.",
                _ when i == shortsCount - 1 => "여기서 다 풀지 못한 핵심 반전과 전체 12컷 심층 분석은 아래 본편 영상에서 바로 이어집니다.",
                _ => $"결국 중요한 건 겉모습이 아니라, 그 이면에 숨어 있는 비용과 구조의 선택입니다."
            };

            shortsCuts.Add(new ScriptCutDraft(
                Index: i + 1,
                Role: role,
                VisualKind: visual,
                NarrationText: narration,
                EstimatedDurationSec: duration,
                AssetKey: asset?.AssetKey,
                Attribution: asset?.Attribution,
                AssetLocalPath: asset?.LocalPath));
        }

        var longformCount = Math.Max(1, theme.Outputs.Longform.TargetCuts);
        var longformBudget = Math.Clamp(theme.Outputs.Longform.TargetDurationSec, 480, 900);
        var longformPerCut = longformBudget / longformCount;
        var longformCuts = new List<ScriptCutDraft>(longformCount);

        for (var i = 0; i < longformCount; i++)
        {
            var asset = assets.Count > 0 ? assets[i % assets.Count] : null;
            var role = LongformCutRoles[i % LongformCutRoles.Length];
            var visual = LongformVisualPattern[i % LongformVisualPattern.Length];
            var duration = i == longformCount - 1
                ? longformBudget - (longformPerCut * (longformCount - 1))
                : longformPerCut;

            var promptHint = promptTemplate.Contains("{{topic}}", StringComparison.Ordinal)
                ? theme.Persona.EditorialAngle
                : theme.Persona.Tone;

            var narration = i == 0
                ? suggestedHook
                : $"[컷 {i + 1:D2} · {role}] {topic} — {promptHint}. 참고 자료: {(asset?.Title ?? firstAsset?.Title ?? theme.DisplayName)}.";

            longformCuts.Add(new ScriptCutDraft(
                Index: i + 1,
                Role: role,
                VisualKind: visual,
                NarrationText: narration,
                EstimatedDurationSec: duration,
                AssetKey: asset?.AssetKey,
                Attribution: asset?.Attribution,
                AssetLocalPath: asset?.LocalPath));
        }

        return Task.FromResult(new GeneratedNarrative(suggestedHook, shortsCuts, longformCuts, hookArchetype));
    }
}

public sealed class EpisodePipeline(FactoryStore store, INarrativeGenerator narrativeGenerator)
{
    public async Task<EpisodeDraft> CreateDraftAsync(
        ThemeManifest theme,
        string topic,
        IReadOnlyList<StoredAsset> assets,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (string.IsNullOrWhiteSpace(topic))
        {
            throw new ArgumentException("Topic must not be empty.", nameof(topic));
        }

        var promptPath = Path.GetFullPath(Path.Combine(theme.ThemeDirectory, theme.Rendering.PromptsDir, "narrative.md"));
        var promptTemplate = File.Exists(promptPath)
            ? await File.ReadAllTextAsync(promptPath, cancellationToken)
            : "{{topic}}";

        var generated = await narrativeGenerator.GenerateAsync(theme, topic.Trim(), promptTemplate, assets, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var episodeId = $"ep-{theme.Id}-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

        var draft = new EpisodeDraft(
            EpisodeId: episodeId,
            ThemeId: theme.Id,
            Topic: topic.Trim(),
            Status: EpisodeStatuses.AwaitingHumanReview,
            SuggestedHook: generated.SuggestedHook,
            ApprovedHook: string.Empty,
            HookApproved: false,
            EditorialCommentary: string.Empty,
            ShortsCuts: generated.ShortsCuts,
            LongformCuts: generated.LongformCuts,
            SourceAssets: assets.ToArray(),
            CreatedAt: now,
            UpdatedAt: now);

        await PersistDraftAsync(draft, cancellationToken);
        return draft;
    }

    public async Task<ReviewApprovalResult> SubmitHumanReviewAsync(
        string episodeId,
        ThemeManifest theme,
        HumanReviewSubmission submission,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(submission);

        var record = await store.GetEpisodeAsync(episodeId, cancellationToken);
        if (record is null)
        {
            return new ReviewApprovalResult(false, "NotFound", [$"Episode '{episodeId}' not found."], null);
        }

        var existing = JsonSerializer.Deserialize(record.DraftJson, EpisodeJsonContext.Default.EpisodeDraft);
        if (existing is null)
        {
            return new ReviewApprovalResult(false, record.Status, ["Failed to deserialize persisted episode draft."], null);
        }

        var errors = new List<string>();
        var trimmedHook = submission.HookText?.Trim() ?? string.Empty;
        var trimmedCommentary = submission.EditorialCommentary?.Trim() ?? string.Empty;

        if (theme.HumanReview.RequireHookApproval && (!submission.ApproveHook || string.IsNullOrWhiteSpace(trimmedHook)))
        {
            errors.Add("Human hook approval is required (ApproveHook must be true with non-empty HookText).");
        }

        if (theme.HumanReview.RequireEditorialCommentary && trimmedCommentary.Length < theme.HumanReview.MinCommentaryChars)
        {
            errors.Add($"Editorial commentary must be at least {theme.HumanReview.MinCommentaryChars} characters (actual: {trimmedCommentary.Length}).");
        }

        if (errors.Count > 0)
        {
            return new ReviewApprovalResult(false, existing.Status, errors, existing);
        }

        var updatedShorts = existing.ShortsCuts
            .Select((cut, idx) => idx == 0 ? cut with { NarrationText = trimmedHook } : cut)
            .ToArray();

        var updatedLongform = existing.LongformCuts
            .Select((cut, idx) => idx == 0 ? cut with { NarrationText = trimmedHook } : cut)
            .ToArray();

        var approved = existing with
        {
            Status = EpisodeStatuses.ApprovedForStoryboard,
            ApprovedHook = trimmedHook,
            HookApproved = true,
            EditorialCommentary = trimmedCommentary,
            ShortsCuts = updatedShorts,
            LongformCuts = updatedLongform,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        await PersistDraftAsync(approved, cancellationToken);
        return new ReviewApprovalResult(true, approved.Status, [], approved);
    }

    public async Task<StoryboardBuildResult> BuildStoryboardsAsync(
        string episodeId,
        ThemeManifest theme,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var record = await store.GetEpisodeAsync(episodeId, cancellationToken);
        if (record is null)
        {
            return FailedStoryboard($"Episode '{episodeId}' not found.");
        }

        var draft = JsonSerializer.Deserialize(record.DraftJson, EpisodeJsonContext.Default.EpisodeDraft);
        if (draft is null)
        {
            return FailedStoryboard("Stored episode draft could not be deserialized.");
        }

        if (!string.Equals(draft.Status, EpisodeStatuses.ApprovedForStoryboard, StringComparison.Ordinal) &&
            !string.Equals(draft.Status, EpisodeStatuses.StoryboardGenerated, StringComparison.Ordinal))
        {
            return FailedStoryboard($"EpisodeNotApproved: Episode '{episodeId}' is in status '{draft.Status}'. Complete human review before building storyboards.");
        }

        if (!draft.HookApproved || string.IsNullOrWhiteSpace(draft.ApprovedHook) ||
            draft.EditorialCommentary.Length < theme.HumanReview.MinCommentaryChars)
        {
            return FailedStoryboard("EpisodeNotApproved: Human review hook or editorial commentary requirements are not satisfied.");
        }

        var result = await Storyboards.StoryboardBuilder.BuildAndWriteAsync(draft, theme, outputDirectory, cancellationToken);
        if (result.IsSuccess)
        {
            var completed = draft with
            {
                Status = EpisodeStatuses.StoryboardGenerated,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await PersistDraftAsync(completed, cancellationToken);
        }

        return result;
    }

    private Task PersistDraftAsync(EpisodeDraft draft, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(draft, EpisodeJsonContext.Default.EpisodeDraft);
        var record = new StoredEpisodeRecord(
            EpisodeId: draft.EpisodeId,
            ThemeId: draft.ThemeId,
            Topic: draft.Topic,
            Status: draft.Status,
            HookText: draft.HookApproved ? draft.ApprovedHook : draft.SuggestedHook,
            HookApproved: draft.HookApproved,
            EditorialCommentary: draft.EditorialCommentary,
            DraftJson: json,
            CreatedAt: draft.CreatedAt,
            UpdatedAt: draft.UpdatedAt);

        return store.SaveEpisodeAsync(record, cancellationToken);
    }

    private static StoryboardBuildResult FailedStoryboard(string error) =>
        new(false, null, null, null, null, null, null, null, [error]);
}
