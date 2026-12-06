using System.Text.Json;
using Microsoft.Data.Sqlite;
using ThemeVideoFactory.Core.Episodes;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class KnowledgeAndEntropyTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-ke-tests-{Guid.NewGuid():N}");

    public KnowledgeAndEntropyTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void TemplateNarrativeGenerator_RotatesAcrossFourDistinctHookArchetypesForEntropy()
    {
        var theme = LoadBuiltInTheme("it-deepdive");
        var hooks = new List<string>();
        var archetypes = new HashSet<HookArchetype>();

        for (var i = 0; i < 4; i++)
        {
            var (archetype, hookText) = TemplateNarrativeGenerator.BuildRotatedHook(theme, ".NET 11 메모리 아키텍처", i);
            archetypes.Add(archetype);
            hooks.Add(hookText);
        }

        Assert.Equal(4, archetypes.Count);
        Assert.Equal(4, hooks.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task BuildStoryboardsAsync_IncludesYpp2027LongformBridgeCtaInShortsBundleAndHtml()
    {
        var theme = LoadBuiltInTheme("it-deepdive");
        var dbPath = Path.Combine(_tempRoot, "factory.sqlite");
        var outDir = Path.Combine(_tempRoot, "out");
        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync();

        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var draft = await pipeline.CreateDraftAsync(theme, "SocketsHttpHandler와 LOH 스트리밍", []);
        var commentary = "YPP 2027-02 기준 롱폼 8,000시간 확보를 위해 쇼츠에서는 핵심 병목 질문만 던지고, 8~12분 본편 12컷 롱폼에서 실제 메모리 프로파일링과 아키텍처 트레이드오프를 깊이 있게 해부합니다.";
        var approved = await pipeline.SubmitHumanReviewAsync(
            draft.EpisodeId,
            theme,
            new HumanReviewSubmission("왜 new HttpClient() 한 줄이 서버 포트를 고갈시킬까요?", true, commentary));
        Assert.True(approved.IsApproved);

        var built = await pipeline.BuildStoryboardsAsync(draft.EpisodeId, theme, outDir);
        Assert.True(built.IsSuccess, string.Join("; ", built.Errors));

        using var shortsDoc = JsonDocument.Parse(await File.ReadAllTextAsync(built.ShortsStoryboardPath!));
        var bridge = shortsDoc.RootElement.GetProperty("longformBridgeCta");
        Assert.Equal(draft.EpisodeId, bridge.GetProperty("targetEpisodeId").GetString());
        Assert.Equal("longform-16x9", bridge.GetProperty("targetFormat").GetString());
        Assert.Equal("8-12min", bridge.GetProperty("targetDurationRange").GetString());
        Assert.False(string.IsNullOrWhiteSpace(bridge.GetProperty("ctaHeadline").GetString()));

        var shortsHtml = await File.ReadAllTextAsync(built.HyperFramesShortsHtmlPath!);
        Assert.Contains("data-cta-target=\"related-longform-video\"", shortsHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KnowledgeSqliteAdapter_ReadsSession1SchemaWithFts5And2CharKoreanFallback_AndStreamsToAssetStore()
    {
        var kbDbPath = Path.Combine(_tempRoot, "knowledge.sqlite");
        await SeedKnowledgeDatabaseAsync(kbDbPath);

        var factoryDbPath = Path.Combine(_tempRoot, "factory.sqlite");
        var mediaDir = Path.Combine(_tempRoot, "media");
        await using var store = new FactoryStore(factoryDbPath);
        await store.InitializeAsync();

        var adapter = new KnowledgeSqliteArchiveAdapter();
        var source = new ArchiveSourceSpec("knowledge-sqlite", kbDbPath, "dotnet11", "owned-original");

        // 1. 3+ char FTS5 trigram query
        var ftsResult = await adapter.FetchCandidatesAsync(source, "dotnet11", 5, CancellationToken.None);
        Assert.Equal(ArchiveFetchStatus.Success, ftsResult.Status);
        Assert.Contains(ftsResult.Candidates, static c => c.ExternalId == "note:adr-004-dotnet11");

        // 2. 2-char Korean LIKE fallback query
        var shortResult = await adapter.FetchCandidatesAsync(source, "영상", 5, CancellationToken.None);
        Assert.Equal(ArchiveFetchStatus.Success, shortResult.Status);
        Assert.Contains(shortResult.Candidates, static c => c.ExternalId == "note:adr-003-video");

        // 3. Full ingestion via AssetIngestor
        var baseTheme = LoadBuiltInTheme("it-deepdive");
        var themeWithTempKb = baseTheme with { Sources = [source] };
        var ingestor = new AssetIngestor([adapter], store);

        var report = await ingestor.IngestAsync(themeWithTempKb, "dotnet11", mediaDir);
        Assert.Equal(1, report.StoredCount);
        var saved = Assert.Single(await store.GetAssetsByThemeAsync("it-deepdive"));
        Assert.True(File.Exists(saved.LocalPath));
        var streamedText = await File.ReadAllTextAsync(saved.LocalPath);
        Assert.Contains("SocketsHttpHandler", streamedText, StringComparison.Ordinal);
    }

    private static async Task SeedKnowledgeDatabaseAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE knowledge_docs (
                id TEXT PRIMARY KEY,
                kind TEXT NOT NULL,
                title TEXT NOT NULL,
                source_url TEXT,
                published_at TEXT NOT NULL,
                one_line_summary TEXT NOT NULL,
                tags TEXT NOT NULL,
                body_md TEXT NOT NULL,
                collected_at TEXT NOT NULL
            );

            CREATE VIRTUAL TABLE knowledge_fts USING fts5(
                title, one_line_summary, tags, body_md,
                content='knowledge_docs', content_rowid='rowid', tokenize='trigram'
            );

            CREATE TRIGGER knowledge_docs_ai AFTER INSERT ON knowledge_docs BEGIN
                INSERT INTO knowledge_fts(rowid, title, one_line_summary, tags, body_md)
                VALUES (new.rowid, new.title, new.one_line_summary, new.tags, new.body_md);
            END;

            INSERT INTO knowledge_docs VALUES (
                'note:adr-004-dotnet11', 'note', 'ADR-004: .NET 11 실무 가드레일',
                'file:///notes/adr-004.md', '2026-12-06T09:00:00.000Z',
                'SocketsHttpHandler와 Stream.CopyToAsync LOH 방어 가이드',
                'adr,dotnet11,csharp14',
                '# ADR-004\nSocketsHttpHandler PooledConnectionLifetime 2m 및 Stream.CopyToAsync 필수.',
                '2026-12-06T09:00:00.000Z'
            );

            INSERT INTO knowledge_docs VALUES (
                'note:adr-003-video', 'note', 'ADR-003: 테마 영상 공장 설계',
                'file:///notes/adr-003.md', '2026-12-06T08:00:00.000Z',
                'HyperFrames와 퍼블릭 도메인 화이트리스트 기반 로컬 영상 공장',
                'adr,video-factory',
                '# ADR-003\n로컬 CPU 환경 영상 렌더링 파이프라인.',
                '2026-12-06T08:00:00.000Z'
            );
            """;
        await cmd.ExecuteNonQueryAsync();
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

        throw new DirectoryNotFoundException($"Theme '{themeId}' not found.");
    }
}
