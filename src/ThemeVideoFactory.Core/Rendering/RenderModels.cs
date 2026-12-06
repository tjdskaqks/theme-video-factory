using System.Text.Json.Serialization;

namespace ThemeVideoFactory.Core.Rendering;

public sealed record RenderFormatRequest(
    string Format,
    string StoryboardJsonPath,
    string HyperFramesHtmlPath,
    string AudioManifestJsonPath,
    string SrtPath,
    string? RemotionPropsJsonPath,
    string OutputMp4Path,
    int MaxCpuConcurrencyPercent,
    bool DryRun = false,
    bool AllowFfmpegFallback = true);

public sealed record RenderPlanDocument(
    string SchemaId,
    string Format,
    int Width,
    int Height,
    double DurationSec,
    string SelectedVideoEncoder,
    bool QsvHardwareAvailable,
    string HyperFramesCheckCommand,
    string HyperFramesRenderCommand,
    string? RemotionRenderCommand,
    string OutputMp4Path,
    IReadOnlyList<string> Notes);

public sealed record RenderFormatResult(
    bool IsSuccess,
    string SelectedVideoEncoder,
    string RenderPlanJsonPath,
    string? OutputMp4Path,
    long OutputBytes,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Notes);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(RenderPlanDocument))]
public sealed partial class RenderJsonContext : JsonSerializerContext;
