namespace ThemeVideoFactory.Core.Audio;

public enum TtsSynthesisStatus
{
    Success,
    CacheHit,
    MissingCredentials,
    Failed
}

public sealed record TtsSynthesisRequest(
    string Text,
    string Provider,
    string VoiceName,
    double SpeakingRate,
    bool BatchDiscountEnabled = false);

public sealed record TtsSynthesisOutcome(
    TtsSynthesisStatus Status,
    string ProviderUsed,
    string? OutputPath,
    long ByteLength,
    string? Message = null);

public sealed record CutAudioEntry(
    int CutIndex,
    string CacheKey,
    string ProviderUsed,
    string VoiceName,
    string AudioPath,
    double DurationSec,
    bool FromCache);

public sealed record StoryboardAudioManifest(
    string SchemaId,
    string EpisodeId,
    string ThemeId,
    string Format,
    double TotalDurationSec,
    int CacheHitCount,
    int SynthesizedCount,
    IReadOnlyList<CutAudioEntry> Cuts,
    IReadOnlyList<string> Notes);

public interface ITtsSynthesizerAdapter
{
    string Provider { get; }

    Task<TtsSynthesisOutcome> SynthesizeToFileAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken);
}
