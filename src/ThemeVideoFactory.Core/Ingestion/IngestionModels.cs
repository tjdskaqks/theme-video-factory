using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Ingestion;

public enum ArchiveFetchStatus
{
    Success,
    RateLimitedOrRejected,
    Failed
}

public sealed record ArchiveFetchResult(
    ArchiveFetchStatus Status,
    IReadOnlyList<AssetCandidate> Candidates,
    int? HttpStatusCode = null,
    string? Message = null);

public interface IArchiveSourceAdapter
{
    string Provider { get; }

    Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken);

    Task<long> StreamAssetToAsync(
        AssetCandidate candidate,
        Stream destination,
        CancellationToken cancellationToken);
}

public sealed record StoredAsset(
    string AssetKey,
    string ThemeId,
    string Provider,
    string ExternalId,
    string Title,
    string CreatorOrInstitution,
    string NormalizedLicense,
    string? Attribution,
    string SourceUrl,
    string LocalPath,
    long ByteLength,
    DateTimeOffset IngestedAt);

public sealed record IngestReport(
    int StoredCount,
    int SkippedDuplicateCount,
    int RejectedByLicenseCount,
    int RateLimitedOrRejectedSourceCount,
    IReadOnlyList<StoredAsset> StoredAssets,
    IReadOnlyList<string> Warnings);
