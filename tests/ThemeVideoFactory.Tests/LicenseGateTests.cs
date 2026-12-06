using ThemeVideoFactory.Core.Licensing;

namespace ThemeVideoFactory.Tests;

public sealed class LicenseGateTests
{
    [Theory]
    [InlineData("met-open-access", "CC0", true, "cc0")]
    [InlineData("met-open-access", "Public Domain", true, "public-domain")]
    [InlineData("aic-iiif", "CC0", true, "cc0")]
    [InlineData("cleveland-open", "CC0", true, "cc0")]
    [InlineData("nga-iiif", "CC0", true, "cc0")]
    [InlineData("smithsonian-cc0", "CC0", true, "cc0")]
    [InlineData("local-curated-md", "owned-original", false, "owned-original")]
    [InlineData("local-curated-md", "CC0", true, "cc0")]
    public void Evaluate_AllowsWhitelistedProvidersAndLicenses(
        string provider,
        string rawLicense,
        bool isPublicDomain,
        string expectedNormalized)
    {
        var candidate = new AssetCandidate(
            Provider: provider,
            ExternalId: "item-1",
            Title: "Water Lilies",
            CreatorOrInstitution: "Claude Monet",
            RawLicense: rawLicense,
            IsPublicDomain: isPublicDomain,
            SourceUrl: "https://example.org/item-1");

        var verdict = LicenseGate.Evaluate(candidate);

        Assert.True(verdict.IsAllowed, verdict.Detail);
        Assert.Null(verdict.RejectReason);
        Assert.Equal(expectedNormalized, verdict.NormalizedLicense);
    }

    [Theory]
    [InlineData("kogl-type-1")]
    [InlineData("공공누리 제1유형")]
    [InlineData("제1유형")]
    public void Evaluate_AllowsEmuseumKoglType1_AndGeneratesRequiredAttribution(string rawKogl)
    {
        var candidate = new AssetCandidate(
            Provider: "emuseum-kogl1",
            ExternalId: "emuseum-42",
            Title: "청자 상감운학문 매병",
            CreatorOrInstitution: "국립중앙박물관",
            RawLicense: rawKogl,
            IsPublicDomain: false,
            SourceUrl: "https://www.emuseum.go.kr/detail?id=42");

        var verdict = LicenseGate.Evaluate(candidate);

        Assert.True(verdict.IsAllowed, verdict.Detail);
        Assert.Equal("kogl-type-1", verdict.NormalizedLicense);
        Assert.NotNull(verdict.RequiredAttribution);
        Assert.Contains("국립중앙박물관", verdict.RequiredAttribution);
        Assert.Contains("청자 상감운학문 매병", verdict.RequiredAttribution);
        Assert.Contains("공공누리 제1유형(출처표시)", verdict.RequiredAttribution);
    }

    [Theory]
    [InlineData("kogl-type-2")]
    [InlineData("kogl-type-3")]
    [InlineData("kogl-type-4")]
    [InlineData("공공누리 제2유형")]
    [InlineData("공공누리 제3유형")]
    [InlineData("공공누리 제4유형")]
    public void Evaluate_BlocksRestrictedKoglTypes2Through4(string rawKogl)
    {
        var candidate = new AssetCandidate(
            Provider: "emuseum-kogl1",
            ExternalId: "emuseum-99",
            Title: "제한 유물",
            CreatorOrInstitution: "국립중앙박물관",
            RawLicense: rawKogl,
            IsPublicDomain: false,
            SourceUrl: "https://www.emuseum.go.kr/detail?id=99");

        var verdict = LicenseGate.Evaluate(candidate);

        Assert.False(verdict.IsAllowed);
        Assert.Equal(LicenseRejectReason.RestrictedKoglType, verdict.RejectReason);
    }

    [Theory]
    [InlineData("CC BY-SA 4.0")]
    [InlineData("cc-by-sa")]
    [InlineData("CC BY-NC 4.0")]
    [InlineData("CC BY-ND 4.0")]
    public void Evaluate_BlocksShareAlikeAndNonCommercialOrNoDerivativesLicenses(string rawLicense)
    {
        var candidate = new AssetCandidate(
            Provider: "met-open-access",
            ExternalId: "bad-1",
            Title: "Derivative Risk Work",
            CreatorOrInstitution: "Unknown",
            RawLicense: rawLicense,
            IsPublicDomain: true,
            SourceUrl: "https://example.org/bad-1");

        var verdict = LicenseGate.Evaluate(candidate);

        Assert.False(verdict.IsAllowed);
        Assert.Equal(LicenseRejectReason.CopyleftOrCommercialRestriction, verdict.RejectReason);
    }

    [Fact]
    public void Evaluate_BlocksUnknownProviderOrNonPublicDomainMuseumAssetOrMissingLicense()
    {
        var unknownProvider = LicenseGate.Evaluate(new AssetCandidate(
            "unknown-blog-scraper", "ub-1", "Photo", "Author", "CC0", true, "https://example.org/1"));
        Assert.False(unknownProvider.IsAllowed);
        Assert.Equal(LicenseRejectReason.UnverifiedOrUnknownSource, unknownProvider.RejectReason);

        var notPublicDomain = LicenseGate.Evaluate(new AssetCandidate(
            "met-open-access", "met-2", "Modern Painting", "Artist", "CC0", false, "https://metmuseum.org/2"));
        Assert.False(notPublicDomain.IsAllowed);
        Assert.Equal(LicenseRejectReason.NotPublicDomain, notPublicDomain.RejectReason);

        var missingLicense = LicenseGate.Evaluate(new AssetCandidate(
            "cleveland-open", "cma-3", "Untitled", "Artist", "", true, "https://clevelandart.org/3"));
        Assert.False(missingLicense.IsAllowed);
        Assert.Equal(LicenseRejectReason.MissingLicense, missingLicense.RejectReason);
    }
}
