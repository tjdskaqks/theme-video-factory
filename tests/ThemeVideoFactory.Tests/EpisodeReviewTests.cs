using ThemeVideoFactory.Core.Episodes;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class EpisodeReviewTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-episode-tests-{Guid.NewGuid():N}");

    public EpisodeReviewTests()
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
    public async Task CreateDraftAsync_GeneratesPersonaDraftInAwaitingHumanReview_AndBlocksStoryboardBeforeApproval()
    {
        var theme = LoadBuiltInTheme("art-history");
        var dbPath = Path.Combine(_tempRoot, "factory.sqlite");
        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync();

        var assets = CreateSampleAssets(theme.Id);
        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());

        var draft = await pipeline.CreateDraftAsync(theme, "모네의 수련과 19세기 합성 안료 혁명", assets);

        Assert.Equal(EpisodeStatuses.AwaitingHumanReview, draft.Status);
        Assert.False(draft.HookApproved);
        Assert.NotEmpty(draft.SuggestedHook);
        Assert.Equal(5, draft.ShortsCuts.Count);
        Assert.Equal(12, draft.LongformCuts.Count);

        var blockedStoryboard = await pipeline.BuildStoryboardsAsync(draft.EpisodeId, theme, Path.Combine(_tempRoot, "out"));
        Assert.False(blockedStoryboard.IsSuccess);
        Assert.Contains(blockedStoryboard.Errors, static e => e.Contains("EpisodeNotApproved", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SubmitHumanReviewAsync_RejectsUnapprovedHookOrShortCommentary_AndPersistsValidApproval()
    {
        var theme = LoadBuiltInTheme("it-deepdive");
        var dbPath = Path.Combine(_tempRoot, "factory.sqlite");
        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync();

        var assets = CreateSampleAssets(theme.Id);
        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var draft = await pipeline.CreateDraftAsync(theme, ".NET 11 LOH 방어와 스트리밍 아키텍처", assets);

        var unapprovedHook = await pipeline.SubmitHumanReviewAsync(
            draft.EpisodeId,
            theme,
            new HumanReviewSubmission(
                HookText: "85KB를 넘긴 이미지 한 장이 왜 서버 전체 GC를 멈추게 만들까요?",
                ApproveHook: false,
                EditorialCommentary: new string('가', 100)));

        Assert.False(unapprovedHook.IsApproved);
        Assert.Equal(EpisodeStatuses.AwaitingHumanReview, unapprovedHook.Status);

        var shortCommentary = await pipeline.SubmitHumanReviewAsync(
            draft.EpisodeId,
            theme,
            new HumanReviewSubmission(
                HookText: "85KB를 넘긴 이미지 한 장이 왜 서버 전체 GC를 멈추게 만들까요?",
                ApproveHook: true,
                EditorialCommentary: "너무 짧은 해설"));

        Assert.False(shortCommentary.IsApproved);
        Assert.Contains(shortCommentary.Errors, static e => e.Contains("80", StringComparison.Ordinal));

        const string validCommentary = "실무에서 고해상도 원화나 PDF를 byte[]로 통째로 적재하면 85KB 임계치를 넘어 LOH로 직행하며, 소형 512MB 컨테이너에서 Gen 2 GC 정지와 OOMKilled로 직결됩니다. 따라서 Stream.CopyToAsync 직결이 비용과 안정성을 동시에 지키는 핵심 분기점입니다.";

        var approved = await pipeline.SubmitHumanReviewAsync(
            draft.EpisodeId,
            theme,
            new HumanReviewSubmission(
                HookText: "85KB를 넘긴 이미지 한 장이 왜 서버 전체 GC를 멈추게 만들까요?",
                ApproveHook: true,
                EditorialCommentary: validCommentary));

        Assert.True(approved.IsApproved, string.Join("; ", approved.Errors));
        Assert.Equal(EpisodeStatuses.ApprovedForStoryboard, approved.Status);
        Assert.NotNull(approved.Episode);
        Assert.True(approved.Episode!.HookApproved);

        var persisted = await store.GetEpisodeAsync(draft.EpisodeId);
        Assert.NotNull(persisted);
        Assert.Equal(EpisodeStatuses.ApprovedForStoryboard, persisted!.Status);
        Assert.True(persisted.HookApproved);
        Assert.Equal(validCommentary, persisted.EditorialCommentary);
    }

    private static ThemeManifest LoadBuiltInTheme(string themeId)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "themes", themeId);
            if (Directory.Exists(candidate))
            {
                var loaded = ThemeCatalog.LoadFromDirectory(candidate);
                Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));
                return loaded.Manifest!;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException($"Built-in theme '{themeId}' not found.");
    }

    private static IReadOnlyList<StoredAsset> CreateSampleAssets(string themeId) =>
    [
        new StoredAsset(
            $"{themeId}:met-open-access:1",
            themeId,
            "met-open-access",
            "1",
            "Water Lilies",
            "Claude Monet",
            "cc0",
            "Water Lilies — Claude Monet (CC0)",
            "https://metmuseum.org/1",
            "media/water-lilies.jpg",
            142_000,
            DateTimeOffset.UtcNow),
        new StoredAsset(
            $"{themeId}:emuseum-kogl1:42",
            themeId,
            "emuseum-kogl1",
            "42",
            "청자 상감운학문 매병",
            "국립중앙박물관",
            "kogl-type-1",
            "출처: 국립중앙박물관, \"청자 상감운학문 매병\", 공공누리 제1유형(출처표시) 조건에 따라 이용",
            "https://www.emuseum.go.kr/detail?id=42",
            "media/celadon.jpg",
            188_500,
            DateTimeOffset.UtcNow)
    ];
}
