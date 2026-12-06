using System.Text.Json.Serialization;

namespace ThemeVideoFactory.Core.Audio;

public sealed record GoogleTtsInputDto(
    [property: JsonPropertyName("text")] string Text);

public sealed record GoogleTtsVoiceDto(
    [property: JsonPropertyName("languageCode")] string LanguageCode,
    [property: JsonPropertyName("name")] string Name);

public sealed record GoogleTtsAudioConfigDto(
    [property: JsonPropertyName("audioEncoding")] string AudioEncoding,
    [property: JsonPropertyName("speakingRate")] double SpeakingRate);

public sealed record GoogleTtsSynthesizeRequest(
    [property: JsonPropertyName("input")] GoogleTtsInputDto Input,
    [property: JsonPropertyName("voice")] GoogleTtsVoiceDto Voice,
    [property: JsonPropertyName("audioConfig")] GoogleTtsAudioConfigDto AudioConfig);

public sealed record GoogleTtsSynthesizeResponse(
    [property: JsonPropertyName("audioContent")] string? AudioContent);

public sealed record GeminiTextPartDto(
    [property: JsonPropertyName("text")] string Text);

public sealed record GeminiContentDto(
    [property: JsonPropertyName("parts")] GeminiTextPartDto[] Parts);

public sealed record GeminiSpeechVoiceConfigDto(
    [property: JsonPropertyName("voiceName")] string VoiceName);

public sealed record GeminiVoiceConfigWrapperDto(
    [property: JsonPropertyName("prebuiltVoiceConfig")] GeminiSpeechVoiceConfigDto PrebuiltVoiceConfig);

public sealed record GeminiSpeechConfigDto(
    [property: JsonPropertyName("voiceConfig")] GeminiVoiceConfigWrapperDto VoiceConfig);

public sealed record GeminiGenerationConfigDto(
    [property: JsonPropertyName("responseModalities")] string[] ResponseModalities,
    [property: JsonPropertyName("speechConfig")] GeminiSpeechConfigDto SpeechConfig);

public sealed record GeminiTtsRequest(
    [property: JsonPropertyName("contents")] GeminiContentDto[] Contents,
    [property: JsonPropertyName("generationConfig")] GeminiGenerationConfigDto GenerationConfig);

public sealed record GeminiInlineDataDto(
    [property: JsonPropertyName("mimeType")] string? MimeType,
    [property: JsonPropertyName("data")] string? Data);

public sealed record GeminiResponsePartDto(
    [property: JsonPropertyName("inlineData")] GeminiInlineDataDto? InlineData);

public sealed record GeminiResponseContentDto(
    [property: JsonPropertyName("parts")] GeminiResponsePartDto[]? Parts);

public sealed record GeminiCandidateDto(
    [property: JsonPropertyName("content")] GeminiResponseContentDto? Content);

public sealed record GeminiTtsResponse(
    [property: JsonPropertyName("candidates")] GeminiCandidateDto[]? Candidates);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(StoryboardAudioManifest))]
[JsonSerializable(typeof(GoogleTtsSynthesizeRequest))]
[JsonSerializable(typeof(GoogleTtsSynthesizeResponse))]
[JsonSerializable(typeof(GeminiTtsRequest))]
[JsonSerializable(typeof(GeminiTtsResponse))]
public sealed partial class TtsJsonContext : JsonSerializerContext;
