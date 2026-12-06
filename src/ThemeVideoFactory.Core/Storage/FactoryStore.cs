using System.Globalization;
using Microsoft.Data.Sqlite;
using ThemeVideoFactory.Core.Ingestion;

namespace ThemeVideoFactory.Core.Storage;

public sealed record StoredEpisodeRecord(
    string EpisodeId,
    string ThemeId,
    string Topic,
    string Status,
    string HookText,
    bool HookApproved,
    string EditorialCommentary,
    string DraftJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed class FactoryStore : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _connection;

    public FactoryStore(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
    }

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (_connection is null)
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Cache = SqliteCacheMode.Shared
                };
                _connection = new SqliteConnection(builder.ConnectionString);
                await _connection.OpenAsync(cancellationToken);
            }

            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                PRAGMA foreign_keys=ON;

                CREATE TABLE IF NOT EXISTS assets (
                    asset_key TEXT PRIMARY KEY,
                    theme_id TEXT NOT NULL,
                    provider TEXT NOT NULL,
                    external_id TEXT NOT NULL,
                    title TEXT NOT NULL,
                    creator TEXT NOT NULL,
                    license TEXT NOT NULL,
                    attribution TEXT NULL,
                    source_url TEXT NOT NULL,
                    local_path TEXT NOT NULL,
                    byte_length INTEGER NOT NULL,
                    ingested_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_assets_theme_id ON assets(theme_id);

                CREATE TABLE IF NOT EXISTS episodes (
                    episode_id TEXT PRIMARY KEY,
                    theme_id TEXT NOT NULL,
                    topic TEXT NOT NULL,
                    status TEXT NOT NULL,
                    hook_text TEXT NOT NULL,
                    hook_approved INTEGER NOT NULL,
                    editorial_commentary TEXT NOT NULL,
                    draft_json TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_episodes_theme_id ON episodes(theme_id);
                """;

            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> AssetExistsAsync(string assetKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var conn = EnsureConnected();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM assets WHERE asset_key = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", assetKey);
            var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
            return scalar is not null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAssetAsync(StoredAsset asset, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var conn = EnsureConnected();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO assets (
                    asset_key, theme_id, provider, external_id, title, creator,
                    license, attribution, source_url, local_path, byte_length, ingested_at
                ) VALUES (
                    $key, $themeId, $provider, $externalId, $title, $creator,
                    $license, $attribution, $sourceUrl, $localPath, $byteLength, $ingestedAt
                )
                ON CONFLICT(asset_key) DO UPDATE SET
                    title = excluded.title,
                    attribution = excluded.attribution,
                    local_path = excluded.local_path,
                    byte_length = excluded.byte_length;
                """;
            cmd.Parameters.AddWithValue("$key", asset.AssetKey);
            cmd.Parameters.AddWithValue("$themeId", asset.ThemeId);
            cmd.Parameters.AddWithValue("$provider", asset.Provider);
            cmd.Parameters.AddWithValue("$externalId", asset.ExternalId);
            cmd.Parameters.AddWithValue("$title", asset.Title);
            cmd.Parameters.AddWithValue("$creator", asset.CreatorOrInstitution);
            cmd.Parameters.AddWithValue("$license", asset.NormalizedLicense);
            cmd.Parameters.AddWithValue("$attribution", (object?)asset.Attribution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sourceUrl", asset.SourceUrl);
            cmd.Parameters.AddWithValue("$localPath", asset.LocalPath);
            cmd.Parameters.AddWithValue("$byteLength", asset.ByteLength);
            cmd.Parameters.AddWithValue("$ingestedAt", asset.IngestedAt.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<StoredAsset>> GetAssetsByThemeAsync(string themeId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var conn = EnsureConnected();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT asset_key, theme_id, provider, external_id, title, creator,
                       license, attribution, source_url, local_path, byte_length, ingested_at
                FROM assets
                WHERE theme_id = $themeId
                ORDER BY ingested_at ASC, asset_key ASC;
                """;
            cmd.Parameters.AddWithValue("$themeId", themeId);

            var list = new List<StoredAsset>();
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                list.Add(new StoredAsset(
                    AssetKey: reader.GetString(0),
                    ThemeId: reader.GetString(1),
                    Provider: reader.GetString(2),
                    ExternalId: reader.GetString(3),
                    Title: reader.GetString(4),
                    CreatorOrInstitution: reader.GetString(5),
                    NormalizedLicense: reader.GetString(6),
                    Attribution: reader.IsDBNull(7) ? null : reader.GetString(7),
                    SourceUrl: reader.GetString(8),
                    LocalPath: reader.GetString(9),
                    ByteLength: reader.GetInt64(10),
                    IngestedAt: DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture)));
            }

            return list;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveEpisodeAsync(StoredEpisodeRecord episode, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var conn = EnsureConnected();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO episodes (
                    episode_id, theme_id, topic, status, hook_text, hook_approved,
                    editorial_commentary, draft_json, created_at, updated_at
                ) VALUES (
                    $id, $themeId, $topic, $status, $hookText, $hookApproved,
                    $commentary, $draftJson, $createdAt, $updatedAt
                )
                ON CONFLICT(episode_id) DO UPDATE SET
                    status = excluded.status,
                    hook_text = excluded.hook_text,
                    hook_approved = excluded.hook_approved,
                    editorial_commentary = excluded.editorial_commentary,
                    draft_json = excluded.draft_json,
                    updated_at = excluded.updated_at;
                """;
            cmd.Parameters.AddWithValue("$id", episode.EpisodeId);
            cmd.Parameters.AddWithValue("$themeId", episode.ThemeId);
            cmd.Parameters.AddWithValue("$topic", episode.Topic);
            cmd.Parameters.AddWithValue("$status", episode.Status);
            cmd.Parameters.AddWithValue("$hookText", episode.HookText);
            cmd.Parameters.AddWithValue("$hookApproved", episode.HookApproved ? 1 : 0);
            cmd.Parameters.AddWithValue("$commentary", episode.EditorialCommentary);
            cmd.Parameters.AddWithValue("$draftJson", episode.DraftJson);
            cmd.Parameters.AddWithValue("$createdAt", episode.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$updatedAt", episode.UpdatedAt.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StoredEpisodeRecord?> GetEpisodeAsync(string episodeId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var conn = EnsureConnected();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT episode_id, theme_id, topic, status, hook_text, hook_approved,
                       editorial_commentary, draft_json, created_at, updated_at
                FROM episodes
                WHERE episode_id = $id
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", episodeId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            return new StoredEpisodeRecord(
                EpisodeId: reader.GetString(0),
                ThemeId: reader.GetString(1),
                Topic: reader.GetString(2),
                Status: reader.GetString(3),
                HookText: reader.GetString(4),
                HookApproved: reader.GetInt32(5) != 0,
                EditorialCommentary: reader.GetString(6),
                DraftJson: reader.GetString(7),
                CreatedAt: DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture),
                UpdatedAt: DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture));
        }
        finally
        {
            _gate.Release();
        }
    }

    private SqliteConnection EnsureConnected()
        => _connection ?? throw new InvalidOperationException("FactoryStore.InitializeAsync must be called before executing queries.");

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }

        _gate.Dispose();
    }
}
