namespace ThemeVideoFactory.Core.Themes;

public sealed record ThemeManifest(
    int SchemaVersion,
    string Id,
    string DisplayName,
    string Language,
    string ThemeDirectory,
    PersonaSpec Persona,
    IReadOnlyList<ArchiveSourceSpec> Sources,
    HumanReviewSpec HumanReview,
    OutputsSpec Outputs,
    RenderingSpec Rendering,
    AudioSpec Audio);

public sealed record PersonaSpec(
    string NarratorRole,
    string Tone,
    string EditorialAngle);

public sealed record ArchiveSourceSpec(
    string Provider,
    string Endpoint,
    string DefaultQuery,
    string RequiredLicense,
    string? ObjectEndpoint = null);

public sealed record HumanReviewSpec(
    bool RequireHookApproval,
    bool RequireEditorialCommentary,
    int MinCommentaryChars);

public sealed record OutputsSpec(
    VideoFormatSpec Shorts,
    VideoFormatSpec Longform,
    bool BlogMarkdownEnabled);

public sealed record VideoFormatSpec(
    bool Enabled,
    int TargetDurationSec,
    string AspectRatio,
    int TargetCuts);

public sealed record RenderingSpec(
    string PrimaryEngine,
    string ChartSceneEngine,
    string TemplatesDir,
    string PromptsDir,
    int MaxCpuConcurrencyPercent,
    IReadOnlyList<string> ForbiddenCssProperties);

public sealed record AudioSpec(
    string TtsProvider,
    string VoiceName,
    double SpeakingRate,
    string WordAligner,
    bool BatchDiscountEnabled = false,
    string? FallbackTtsProvider = null,
    string? FallbackVoiceName = null);

public sealed record ThemeLoadResult(
    bool IsSuccess,
    ThemeManifest? Manifest,
    IReadOnlyList<string> Errors,
    string SourceDirectory);
