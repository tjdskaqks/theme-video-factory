using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class ThemeCatalogTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-theme-tests-{Guid.NewGuid():N}");

    public ThemeCatalogTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DiscoverAll_LoadsAllThreeBuiltInThemesWithoutCodeChanges()
    {
        var themesRoot = FindThemesRoot();

        var results = ThemeCatalog.DiscoverAll(themesRoot);

        Assert.Equal(4, results.Count);
        Assert.All(results, static r =>
        {
            Assert.True(r.IsSuccess, string.Join("; ", r.Errors));
            Assert.NotNull(r.Manifest);
        });

        var ids = results.Select(static r => r.Manifest!.Id).OrderBy(static id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(["art-history", "it-deepdive", "story-anime", "urban-engineering"], ids);

        var art = results.Single(static r => r.Manifest!.Id == "art-history").Manifest!;
        Assert.Equal(3, art.Sources.Count);
        Assert.Equal("hyperframes", art.Rendering.PrimaryEngine);
        Assert.Equal("remotion", art.Rendering.ChartSceneEngine);
        Assert.Equal(12, art.Outputs.Longform.TargetCuts);
        Assert.Equal(5, art.Outputs.Shorts.TargetCuts);
    }

    [Fact]
    public void LoadFromDirectory_RejectsForbiddenEdgeTtsProvider()
    {
        var dir = CreateThemeFixture(ttsProvider: "edge-tts");

        var result = ThemeCatalog.LoadFromDirectory(dir);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Contains("edge-tts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LoadFromDirectory_RejectsCpuConcurrencyAboveFiftyPercent()
    {
        var dir = CreateThemeFixture(maxCpuConcurrencyPercent: 75);

        var result = ThemeCatalog.LoadFromDirectory(dir);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Contains("maxCpuConcurrencyPercent", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LoadFromDirectory_RejectsForbiddenCssFiltersInTemplate()
    {
        var dir = CreateThemeFixture(templateCss: ".glass { backdrop-filter: blur(8px); filter: blur(4px); }");

        var result = ThemeCatalog.LoadFromDirectory(dir);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Contains("backdrop-filter", StringComparison.OrdinalIgnoreCase) || e.Contains("blur", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LoadFromDirectory_RejectsDisabledHumanReviewGuardrails()
    {
        var dir = CreateThemeFixture(requireHookApproval: false, requireEditorialCommentary: false);

        var result = ThemeCatalog.LoadFromDirectory(dir);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Contains("humanReview", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("https://collectionapi.metmuseum.org/public/collection/v1")]
    [InlineData("https://collectionapi.metmuseum.org/public/collection/v1/search")]
    public void LoadFromDirectory_RejectsDeprecatedMetV1SearchEndpoint(string deprecatedEndpoint)
    {
        var dir = CreateThemeFixture(metEndpoint: deprecatedEndpoint);

        var result = ThemeCatalog.LoadFromDirectory(dir);

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, static e => e.Contains("v1.1/search", StringComparison.OrdinalIgnoreCase));
    }

    private string CreateThemeFixture(
        string ttsProvider = "google-cloud-tts",
        int maxCpuConcurrencyPercent = 50,
        string templateCss = ".card { background: #111; }",
        bool requireHookApproval = true,
        bool requireEditorialCommentary = true,
        string metEndpoint = "https://collectionapi.metmuseum.org/public/collection/v1.1/search")
    {
        var dir = Path.Combine(_tempRoot, $"theme-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "prompts"));
        Directory.CreateDirectory(Path.Combine(dir, "templates"));

        File.WriteAllText(Path.Combine(dir, "prompts", "narrative.md"), "# Prompt\n{{topic}}");
        File.WriteAllText(
            Path.Combine(dir, "templates", "scene.html"),
            $"<!DOCTYPE html><html><head><style>{templateCss}</style></head><body>{{{{body}}}}</body></html>");

        var yaml = $"""
            schemaVersion: 1
            id: custom-test
            displayName: "테스트 테마"
            language: ko-KR

            persona:
              narratorRole: "분석가"
              tone: "차분함"
              editorialAngle: "구조적 관점"

            sources:
              - provider: met-open-access
                endpoint: "{metEndpoint}"
                objectEndpoint: "https://collectionapi.metmuseum.org/public/collection/v1/objects"
                defaultQuery: "sculpture"
                requiredLicense: cc0

            humanReview:
              requireHookApproval: {(requireHookApproval ? "true" : "false")}
              requireEditorialCommentary: {(requireEditorialCommentary ? "true" : "false")}
              minCommentaryChars: 80

            outputs:
              shorts:
                enabled: true
                targetDurationSec: 58
                aspectRatio: "9:16"
                targetCuts: 5
              longform:
                enabled: true
                targetDurationSec: 600
                aspectRatio: "16:9"
                targetCuts: 12
              blogMarkdown:
                enabled: true

            rendering:
              primaryEngine: hyperframes
              chartSceneEngine: remotion
              templatesDir: "./templates"
              promptsDir: "./prompts"
              maxCpuConcurrencyPercent: {maxCpuConcurrencyPercent}
              forbiddenCssProperties:
                - filter:blur
                - backdrop-filter

            audio:
              ttsProvider: {ttsProvider}
              voiceName: "ko-KR-Neural2-C"
              speakingRate: 1.0
              wordAligner: faster-whisper-int8
            """;

        File.WriteAllText(Path.Combine(dir, "theme.yaml"), yaml);
        return dir;
    }

    private static string FindThemesRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "themes");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate themes directory.");
    }
}
