using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Episodes;

public static class EpisodeStatuses
{
    public const string AwaitingHumanReview = "AwaitingHumanReview";
    public const string ApprovedForStoryboard = "ApprovedForStoryboard";
    public const string StoryboardGenerated = "StoryboardGenerated";
}

public sealed record ScriptCutDraft(
    int Index,
    string Role,
    string VisualKind,
    string NarrationText,
    int EstimatedDurationSec,
    string? AssetKey,
    string? Attribution,
    string? AssetLocalPath = null);

public sealed record EpisodeDraft(
    string EpisodeId,
    string ThemeId,
    string Topic,
    string Status,
    string SuggestedHook,
    string ApprovedHook,
    bool HookApproved,
    string EditorialCommentary,
    IReadOnlyList<ScriptCutDraft> ShortsCuts,
    IReadOnlyList<ScriptCutDraft> LongformCuts,
    IReadOnlyList<StoredAsset> SourceAssets,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record HumanReviewSubmission(
    string HookText,
    bool ApproveHook,
    string EditorialCommentary);

public sealed record ReviewApprovalResult(
    bool IsApproved,
    string Status,
    IReadOnlyList<string> Errors,
    EpisodeDraft? Episode);

public interface INarrativeGenerator
{
    Task<GeneratedNarrative> GenerateAsync(
        ThemeManifest theme,
        string topic,
        string promptTemplate,
        IReadOnlyList<StoredAsset> assets,
        CancellationToken cancellationToken);
}

public enum HookArchetype
{
    CounterIntuitiveQuestion,
    IncidentOrFailureFirst,
    SystemParadox,
    TradeoffExpose
}

public sealed record GeneratedNarrative(
    string SuggestedHook,
    IReadOnlyList<ScriptCutDraft> ShortsCuts,
    IReadOnlyList<ScriptCutDraft> LongformCuts,
    HookArchetype HookArchetype = HookArchetype.CounterIntuitiveQuestion);
