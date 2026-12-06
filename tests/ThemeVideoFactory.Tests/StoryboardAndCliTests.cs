using System.Text.Json;
using ThemeVideoFactory.Cli;
using ThemeVideoFactory.Core.Episodes;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class StoryboardAndCliTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-sb-tests-{Guid.NewGuid():N}");

    public StoryboardAndCliTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task BuildStoryboardsAsync_GeneratesDualShortsAnd12CutLongform_RoutesEngines_EnforcesDynamicMotion_AndWritesKoglAttributionBlog()
    {
        var theme = LoadBuiltInTheme("art-history");
        var dbPath = Path.Combine(_tempRoot, "factory.sqlite");
        var outDir = Path.Combine(_tempRoot, "bundle");
        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync();

        var assets = new StoredAsset[]
        {
            new("art-history:met-open-access:436535", "art-history", "met-open-access", "436535", "Wheat Field with Cypresses", "Vincent van Gogh", "cc0", "Wheat Field with Cypresses — Vincent van Gogh (CC0)", "https://metmuseum.org/436535", "media/met_436535.jpg", 150_000, DateTimeOffset.UtcNow),
            new("art-history:emuseum-kogl1:PS01001001", "art-history", "emuseum-kogl1", "PS01001001", "청자 상감운학문 매병", "국립중앙박물관", "kogl-type-1", "출처: 국립중앙박물관, \"청자 상감운학문 매병\", 공공누리 제1유형(출처표시) 조건에 따라 이용", "https://www.emuseum.go.kr/detail?id=PS01001001", "media/emuseum_PS01001001.jpg", 180_000, DateTimeOffset.UtcNow)
        };

        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var draft = await pipeline.CreateDraftAsync(theme, "동서양 푸른 안료와 유약의 화학 혁명", assets);

        const string approvedHook = "왜 19세기 유럽 화가들과 고려 도공들은 똑같이 '푸른빛'을 얻기 위해 목숨을 걸었을까요?";
        const string commentary = "단순한 미적 취향이 아니라 광물 수급망, 가마 소성 온도 제어, 그리고 합성 코발트 안료의 대량생산이 예술 사조를 바꾼 결정적 분기점이었습니다. 본 에피소드에서는 공학·경제사적 맥락으로 두 시대를 직접 비교합니다.";

        var review = await pipeline.SubmitHumanReviewAsync(
            draft.EpisodeId,
            theme,
            new HumanReviewSubmission(approvedHook, true, commentary));
        Assert.True(review.IsApproved, string.Join("; ", review.Errors));

        var result = await pipeline.BuildStoryboardsAsync(draft.EpisodeId, theme, outDir);

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.NotNull(result.ShortsStoryboardPath);
        Assert.NotNull(result.LongformStoryboardPath);
        Assert.NotNull(result.HyperFramesShortsHtmlPath);
        Assert.NotNull(result.HyperFramesLongformHtmlPath);
        Assert.NotNull(result.RemotionChartPropsPath);
        Assert.NotNull(result.BlogMarkdownPath);

        // 1. Shorts bundle checks: 9:16, 5 cuts, <= 58s, approved hook on cut 1
        using var shortsDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.ShortsStoryboardPath!));
        Assert.Equal("9:16", shortsDoc.RootElement.GetProperty("aspectRatio").GetString());
        Assert.Equal(1080, shortsDoc.RootElement.GetProperty("width").GetInt32());
        Assert.Equal(1920, shortsDoc.RootElement.GetProperty("height").GetInt32());
        Assert.True(shortsDoc.RootElement.GetProperty("totalDurationSec").GetInt32() <= 58);
        var shortsCuts = shortsDoc.RootElement.GetProperty("cuts");
        Assert.Equal(5, shortsCuts.GetArrayLength());
        Assert.Equal(approvedHook, shortsCuts[0].GetProperty("narrationText").GetString());

        // 2. Longform bundle checks: 16:9, 12 cuts, 480~900s, no 3 consecutive archival-still, >= 4 dynamic cuts
        using var longDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.LongformStoryboardPath!));
        Assert.Equal("16:9", longDoc.RootElement.GetProperty("aspectRatio").GetString());
        Assert.Equal(1920, longDoc.RootElement.GetProperty("width").GetInt32());
        Assert.Equal(1080, longDoc.RootElement.GetProperty("height").GetInt32());
        var totalLongSec = longDoc.RootElement.GetProperty("totalDurationSec").GetInt32();
        Assert.InRange(totalLongSec, 480, 900);

        var longCuts = longDoc.RootElement.GetProperty("cuts");
        Assert.Equal(12, longCuts.GetArrayLength());

        var consecutiveStills = 0;
        var dynamicCount = 0;
        var remotionCount = 0;
        var hyperFramesCount = 0;

        foreach (var cut in longCuts.EnumerateArray())
        {
            var visual = cut.GetProperty("visualKind").GetString()!;
            var engine = cut.GetProperty("renderEngine").GetString()!;

            if (visual == "archival-still")
            {
                consecutiveStills++;
                Assert.True(consecutiveStills < 3, "Found 3 or more consecutive archival-still cuts.");
            }
            else
            {
                consecutiveStills = 0;
                dynamicCount++;
            }

            if (visual is "remotion-chart" or "remotion-timeline")
            {
                Assert.Equal("remotion", engine);
                remotionCount++;
            }
            else
            {
                Assert.Equal("hyperframes", engine);
                hyperFramesCount++;
            }
        }

        Assert.True(dynamicCount >= 4);
        Assert.True(remotionCount >= 1);
        Assert.True(hyperFramesCount >= 1);

        // 3. HyperFrames HTML checks: deterministic GSAP & zero forbidden CSS filters
        var hfHtml = await File.ReadAllTextAsync(result.HyperFramesLongformHtmlPath!);
        Assert.Contains("hyperframes", hfHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("backdrop-filter", hfHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("filter:blur", hfHtml.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);

        // 4. Remotion v4.0.544~548 compatibility checks: strict schemaVersion props, --output, no deprecated --quality, CPU <= 50%
        var remotionJson = await File.ReadAllTextAsync(result.RemotionChartPropsPath!);
        using var remotionDoc = JsonDocument.Parse(remotionJson);
        Assert.Equal("remotion-chart-props/v1", remotionDoc.RootElement.GetProperty("schemaId").GetString());
        var cliArgs = remotionDoc.RootElement.GetProperty("renderCommandHint").GetString()!;
        Assert.Contains("--output", cliArgs, StringComparison.Ordinal);
        Assert.Contains("--concurrency", cliArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("--quality", cliArgs, StringComparison.Ordinal);
        Assert.True(remotionDoc.RootElement.GetProperty("maxCpuConcurrencyPercent").GetInt32() <= 50);

        // 5. Blog markdown checks: editorial commentary + mandatory KOGL Type 1 attribution
        var blogMd = await File.ReadAllTextAsync(result.BlogMarkdownPath!);
        Assert.Contains(approvedHook, blogMd, StringComparison.Ordinal);
        Assert.Contains(commentary, blogMd, StringComparison.Ordinal);
        Assert.Contains("공공누리 제1유형(출처표시)", blogMd, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("art-history")]
    [InlineData("it-deepdive")]
    [InlineData("story-anime")]
    [InlineData("urban-engineering")]
    public async Task CliRunner_RunsEndToEndPipelineAcrossAllThreeThemesWithoutCodeChanges(string themeId)
    {
        var themeDir = FindThemeDirectory(themeId);
        var workDir = Path.Combine(_tempRoot, $"cli-{themeId}");
        var dbPath = Path.Combine(workDir, "factory.sqlite");
        var mediaDir = Path.Combine(workDir, "media");
        var outDir = Path.Combine(workDir, "output");

        Assert.Equal(0, await RunCliAsync(["themes", "validate", themeDir]));
        Assert.Equal(0, await RunCliAsync(["ingest", "--theme", themeDir, "--db", dbPath, "--media-dir", mediaDir, "--offline-seed"]));

        var (draftCode, draftStdout, _) = await RunCliWithOutputAsync(["draft", "--theme", themeDir, "--topic", $"{themeId} 심층 분석", "--db", dbPath]);
        Assert.Equal(0, draftCode);
        var episodeId = ExtractLineValue(draftStdout, "EPISODE_ID=");
        Assert.False(string.IsNullOrWhiteSpace(episodeId));

        var commentary = $"[{themeId}] 제작자 직접 검수 해설입니다. 단순 자료 요약을 넘어서 실제 설계 제약, 비용 구조, 역사적·기술적 트레이드오프를 비교 분석하여 고유한 관점을 제공합니다.";
        Assert.Equal(0, await RunCliAsync([
            "approve",
            "--episode", episodeId,
            "--theme", themeDir,
            "--hook", $"{themeId}에서 가장 많이 오해하는 핵심 질문 하나를 지금 바로 해부합니다.",
            "--commentary", commentary,
            "--db", dbPath
        ]));

        Assert.Equal(0, await RunCliAsync(["storyboard", "--episode", episodeId, "--theme", themeDir, "--out", outDir, "--db", dbPath]));

        Assert.True(File.Exists(Path.Combine(outDir, "shorts-storyboard.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "longform-storyboard.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "hyperframes-shorts", "index.html")));
        Assert.True(File.Exists(Path.Combine(outDir, "hyperframes-longform", "index.html")));
        Assert.True(File.Exists(Path.Combine(outDir, "remotion-charts", "props.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "blog-post.md")));
    }

    private static async Task<int> RunCliAsync(string[] args)
    {
        var (code, _, _) = await RunCliWithOutputAsync(args);
        return code;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunCliWithOutputAsync(string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliRunner.RunAsync(args, stdout, stderr, CancellationToken.None);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string ExtractLineValue(string output, string prefix)
    {
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return line[prefix.Length..].Trim().ToString();
            }
        }

        return string.Empty;
    }

    private static ThemeManifest LoadBuiltInTheme(string themeId)
    {
        var loaded = ThemeCatalog.LoadFromDirectory(FindThemeDirectory(themeId));
        Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));
        return loaded.Manifest!;
    }

    private static string FindThemeDirectory(string themeId)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "themes", themeId);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException($"Built-in theme '{themeId}' not found.");
    }
}
