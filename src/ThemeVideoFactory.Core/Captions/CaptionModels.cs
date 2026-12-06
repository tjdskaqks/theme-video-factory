using System.Text.Json.Serialization;
using ThemeVideoFactory.Core.Storyboards;

namespace ThemeVideoFactory.Core.Captions;

public sealed record WordTimestamp(
    string Word,
    double StartSec,
    double EndSec);

public sealed record AlignedCutCaption(
    int CutIndex,
    double StartSec,
    double EndSec,
    string Text,
    string AlignerUsed,
    IReadOnlyList<WordTimestamp> Words);

public sealed record AlignedCaptionsDocument(
    string SchemaId,
    string EpisodeId,
    string ThemeId,
    string Format,
    double TotalDurationSec,
    IReadOnlyList<AlignedCutCaption> Cuts,
    IReadOnlyList<string> Warnings);

public sealed record AlignedStoryboardResult(
    StoryboardDocument AlignedStoryboard,
    AlignedCaptionsDocument Captions,
    string CaptionsJsonPath,
    string SrtPath,
    string AlignedStoryboardJsonPath);

public sealed record WhisperWordDto(
    [property: JsonPropertyName("word")] string Word,
    [property: JsonPropertyName("start")] double Start,
    [property: JsonPropertyName("end")] double End);

public sealed record WhisperWorkerOutputDto(
    [property: JsonPropertyName("pyavVersion")] string? PyAvVersion,
    [property: JsonPropertyName("computeType")] string? ComputeType,
    [property: JsonPropertyName("words")] WhisperWordDto[]? Words);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AlignedCaptionsDocument))]
[JsonSerializable(typeof(WhisperWorkerOutputDto))]
public sealed partial class CaptionJsonContext : JsonSerializerContext;
