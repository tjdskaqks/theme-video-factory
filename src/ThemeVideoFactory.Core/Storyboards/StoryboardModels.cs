using System.Text.Json.Serialization;

namespace ThemeVideoFactory.Core.Storyboards;

public sealed record StoryboardCut(
    int Index,
    string Role,
    string VisualKind,
    string RenderEngine,
    string NarrationText,
    int StartSec,
    int DurationSec,
    string? AssetKey,
    string? Attribution,
    string? AssetLocalPath = null);

public sealed record LongformBridgeCta(
    string TargetEpisodeId,
    string TargetFormat,
    string TargetDurationRange,
    string CtaHeadline,
    string CliffhangerQuestion);

public sealed record StoryboardDocument(
    string SchemaId,
    string EpisodeId,
    string ThemeId,
    string Topic,
    string Format,
    string AspectRatio,
    int Width,
    int Height,
    int TotalDurationSec,
    string PrimaryEngine,
    string ChartSceneEngine,
    string TtsProvider,
    string WordAligner,
    string ApprovedHook,
    IReadOnlyList<StoryboardCut> Cuts,
    LongformBridgeCta? LongformBridgeCta = null);

public sealed record RemotionChartSceneItem(
    int CutIndex,
    string Role,
    string VisualKind,
    int StartSec,
    int DurationSec,
    string Headline,
    string NarrationText);

public sealed record RemotionChartPropsDocument(
    string SchemaId,
    string EpisodeId,
    string ThemeId,
    string CompositionId,
    int Fps,
    int Width,
    int Height,
    int MaxCpuConcurrencyPercent,
    int RecommendedWorkers,
    string RenderCommandHint,
    IReadOnlyList<RemotionChartSceneItem> Scenes);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoryboardDocument))]
[JsonSerializable(typeof(RemotionChartPropsDocument))]
public sealed partial class StoryboardJsonContext : JsonSerializerContext;
