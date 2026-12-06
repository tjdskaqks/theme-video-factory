using System.Collections.Frozen;

namespace ThemeVideoFactory.Core.Licensing;

public static class LicenseGate
{
    private sealed record ArchiveProviderPolicy(
        FrozenSet<string> AllowedNormalizedLicenses,
        bool RequiresPublicDomainFlag,
        bool RequiresKoglAttribution);

    private static readonly FrozenDictionary<string, ArchiveProviderPolicy> ProviderPolicies =
        new Dictionary<string, ArchiveProviderPolicy>(StringComparer.OrdinalIgnoreCase)
        {
            ["met-open-access"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0", "public-domain"),
                RequiresPublicDomainFlag: true,
                RequiresKoglAttribution: false),
            ["aic-iiif"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0", "public-domain"),
                RequiresPublicDomainFlag: true,
                RequiresKoglAttribution: false),
            ["cleveland-open"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0", "public-domain"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false),
            ["nga-iiif"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0", "public-domain"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false),
            ["smithsonian-cc0"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false),
            ["emuseum-kogl1"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "kogl-type-1"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: true),
            ["local-curated-md"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "owned-original", "cc0"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false),
            ["wikimedia-commons"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "cc0", "public-domain"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false),
            ["knowledge-sqlite"] = new(
                FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "owned-original", "cc0"),
                RequiresPublicDomainFlag: false,
                RequiresKoglAttribution: false)
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static LicenseVerdict Evaluate(AssetCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (string.IsNullOrWhiteSpace(candidate.Provider) ||
            !ProviderPolicies.TryGetValue(candidate.Provider.Trim(), out var policy))
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.UnverifiedOrUnknownSource,
                string.Empty,
                null,
                $"Provider '{candidate.Provider}' is not in the approved archive whitelist.");
        }

        if (string.IsNullOrWhiteSpace(candidate.RawLicense))
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.MissingLicense,
                string.Empty,
                null,
                "Asset candidate has an empty license string.");
        }

        var normalized = NormalizeLicense(candidate.RawLicense);

        if (normalized is "kogl-type-2" or "kogl-type-3" or "kogl-type-4")
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.RestrictedKoglType,
                normalized,
                null,
                $"KOGL license '{candidate.RawLicense}' is blocked; only KOGL Type 1 (출처표시) is permitted.");
        }

        if (IsCopyleftOrRestrictedCc(candidate.RawLicense, normalized))
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.CopyleftOrCommercialRestriction,
                normalized,
                null,
                $"License '{candidate.RawLicense}' imposes ShareAlike, NonCommercial, or NoDerivatives restrictions.");
        }

        if (policy.RequiresPublicDomainFlag && !candidate.IsPublicDomain)
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.NotPublicDomain,
                normalized,
                null,
                $"Provider '{candidate.Provider}' requires IsPublicDomain=true.");
        }

        if (!policy.AllowedNormalizedLicenses.Contains(normalized))
        {
            return new LicenseVerdict(
                false,
                LicenseRejectReason.LicenseNotAllowedForProvider,
                normalized,
                null,
                $"Normalized license '{normalized}' is not permitted for provider '{candidate.Provider}'.");
        }

        string? attribution = null;
        if (policy.RequiresKoglAttribution)
        {
            var institution = string.IsNullOrWhiteSpace(candidate.CreatorOrInstitution)
                ? "국립중앙박물관"
                : candidate.CreatorOrInstitution.Trim();
            var title = string.IsNullOrWhiteSpace(candidate.Title) ? "무제" : candidate.Title.Trim();
            attribution = $"출처: {institution}, \"{title}\", 공공누리 제1유형(출처표시) 조건에 따라 이용";
        }
        else if (!string.IsNullOrWhiteSpace(candidate.CreatorOrInstitution))
        {
            attribution = $"{candidate.Title} — {candidate.CreatorOrInstitution} ({normalized.ToUpperInvariant()})";
        }

        return new LicenseVerdict(
            true,
            null,
            normalized,
            attribution,
            $"Approved under '{normalized}' for provider '{candidate.Provider}'.");
    }

    private static bool IsCopyleftOrRestrictedCc(string rawLicense, string normalized)
    {
        return normalized.Contains("by-sa", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("by-nc", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("by-nd", StringComparison.OrdinalIgnoreCase)
            || rawLicense.Contains("sharealike", StringComparison.OrdinalIgnoreCase)
            || rawLicense.Contains("noncommercial", StringComparison.OrdinalIgnoreCase)
            || rawLicense.Contains("noderivatives", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLicense(string raw)
    {
        var trimmed = raw.Trim();
        var compact = trimmed
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("_", "-", StringComparison.Ordinal)
            .ToLowerInvariant();

        if (compact is "cc0" or "cc0-1.0" or "cc01.0" or "cc-0")
        {
            return "cc0";
        }

        if (compact is "publicdomain" or "public-domain" or "pd" or "pdm")
        {
            return "public-domain";
        }

        if (compact is "owned-original" or "ownedoriginal" or "original")
        {
            return "owned-original";
        }

        if (compact.Contains("제1유형", StringComparison.Ordinal) || compact is "kogl-type-1" or "kogl1" or "type-1" or "type1")
        {
            return "kogl-type-1";
        }

        if (compact.Contains("제2유형", StringComparison.Ordinal) || compact is "kogl-type-2" or "kogl2" or "type-2" or "type2")
        {
            return "kogl-type-2";
        }

        if (compact.Contains("제3유형", StringComparison.Ordinal) || compact is "kogl-type-3" or "kogl3" or "type-3" or "type3")
        {
            return "kogl-type-3";
        }

        if (compact.Contains("제4유형", StringComparison.Ordinal) || compact is "kogl-type-4" or "kogl4" or "type-4" or "type4")
        {
            return "kogl-type-4";
        }

        return trimmed.ToLowerInvariant().Replace(' ', '-');
    }
}
