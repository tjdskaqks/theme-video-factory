namespace ThemeVideoFactory.Core.Licensing;

public sealed record AssetCandidate(
    string Provider,
    string ExternalId,
    string Title,
    string CreatorOrInstitution,
    string RawLicense,
    bool IsPublicDomain,
    string SourceUrl,
    string? MediaDownloadUrl = null,
    string MediaExtension = ".jpg");

public enum LicenseRejectReason
{
    UnverifiedOrUnknownSource,
    MissingLicense,
    NotPublicDomain,
    RestrictedKoglType,
    CopyleftOrCommercialRestriction,
    LicenseNotAllowedForProvider
}

public sealed record LicenseVerdict(
    bool IsAllowed,
    LicenseRejectReason? RejectReason,
    string NormalizedLicense,
    string? RequiredAttribution,
    string Detail);
