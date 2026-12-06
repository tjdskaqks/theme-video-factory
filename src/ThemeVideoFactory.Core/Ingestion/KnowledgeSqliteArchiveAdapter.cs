using System.Text;
using Microsoft.Data.Sqlite;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Ingestion;

public sealed class KnowledgeSqliteArchiveAdapter : IArchiveSourceAdapter
{
    private const string DbPathPrefix = "ksqlite://";
    private const char Separator = '|';

    public string Provider => "knowledge-sqlite";

    public async Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var dbPath = ResolveDatabasePath(source.Endpoint);
        if (!File.Exists(dbPath))
        {
            return new ArchiveFetchResult(
                ArchiveFetchStatus.Success,
                [],
                Message: $"Knowledge SQLite DB not found at '{dbPath}'; skipped.");
        }

        var limit = Math.Clamp(maxItems, 1, 20);
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync(cancellationToken);

        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA busy_timeout = 5000;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var cmd = BuildSearchCommand(connection, query, limit);
        var candidates = new List<AssetCandidate>();

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetString(0);
            var kind = reader.GetString(1);
            var title = reader.GetString(2);
            var sourceUrl = reader.IsDBNull(3) ? $"knowledge://{id}" : reader.GetString(3);

            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: id,
                Title: title,
                CreatorOrInstitution: $"Local Knowledge DB ({kind})",
                RawLicense: "owned-original",
                IsPublicDomain: false,
                SourceUrl: sourceUrl,
                MediaDownloadUrl: $"{DbPathPrefix}{dbPath}{Separator}{id}",
                MediaExtension: ".md"));
        }

        return new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates);
    }

    public async Task<long> StreamAssetToAsync(
        AssetCandidate candidate,
        Stream destination,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl) ||
            !candidate.MediaDownloadUrl.StartsWith(DbPathPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Invalid knowledge-sqlite descriptor for '{candidate.ExternalId}'.");
        }

        var payload = candidate.MediaDownloadUrl[DbPathPrefix.Length..];
        var sepIndex = payload.LastIndexOf(Separator);
        if (sepIndex <= 0 || sepIndex + 1 >= payload.Length)
        {
            throw new InvalidOperationException($"Malformed knowledge-sqlite descriptor '{candidate.MediaDownloadUrl}'.");
        }

        var dbPath = payload[..sepIndex];
        var docId = payload[(sepIndex + 1)..];

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync(cancellationToken);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT title, kind, one_line_summary, tags, body_md, source_url
            FROM knowledge_docs
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", docId);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new FileNotFoundException($"Knowledge document '{docId}' not found in '{dbPath}'.");
        }

        var title = reader.GetString(0);
        var kind = reader.GetString(1);
        var summary = reader.GetString(2);
        var tags = reader.GetString(3);
        var bodyMd = reader.GetString(4);
        var sourceUrl = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);

        var startPos = destination.CanSeek ? destination.Position : 0;
        await using (var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true))
        {
            await writer.WriteLineAsync("---");
            await writer.WriteLineAsync($"id: {docId}");
            await writer.WriteLineAsync($"kind: {kind}");
            await writer.WriteLineAsync($"tags: {tags}");
            if (!string.IsNullOrEmpty(sourceUrl))
            {
                await writer.WriteLineAsync($"sourceUrl: {sourceUrl}");
            }

            await writer.WriteLineAsync("---");
            await writer.WriteLineAsync($"# {title}");
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"> {summary}");
            await writer.WriteLineAsync();
            await writer.WriteLineAsync(bodyMd);
            await writer.FlushAsync(cancellationToken);
        }

        return destination.CanSeek ? destination.Position - startPos : destination.Length;
    }

    private static SqliteCommand BuildSearchCommand(SqliteConnection connection, string query, int limit)
    {
        var cmd = connection.CreateCommand();
        var terms = (query ?? string.Empty)
            .Trim()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (terms.Length == 0)
        {
            cmd.CommandText = """
                SELECT d.id, d.kind, d.title, d.source_url
                FROM knowledge_docs d
                ORDER BY CASE WHEN d.kind = 'note' THEN 0 ELSE 1 END, d.published_at DESC
                LIMIT $limit;
                """;
            cmd.Parameters.Add("$limit", SqliteType.Integer).Value = limit;
            return cmd;
        }

        var longTerms = terms.Where(static t => t.Length >= 3).ToArray();
        var shortTerms = terms.Where(static t => t.Length < 3).ToArray();

        if (shortTerms.Length == 0)
        {
            var ftsExpr = string.Join(" ", longTerms.Select(static t => $"\"{t.Replace("\"", "\"\"", StringComparison.Ordinal)}\""));
            cmd.CommandText = """
                SELECT d.id, d.kind, d.title, d.source_url
                FROM knowledge_fts f
                JOIN knowledge_docs d ON d.rowid = f.rowid
                WHERE knowledge_fts MATCH $fts
                ORDER BY CASE WHEN d.kind = 'note' THEN 0 ELSE 1 END, bm25(knowledge_fts), d.published_at DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$fts", ftsExpr);
            cmd.Parameters.Add("$limit", SqliteType.Integer).Value = limit;
            return cmd;
        }

        var sql = new StringBuilder("""
            SELECT d.id, d.kind, d.title, d.source_url
            FROM knowledge_docs d
            WHERE 1 = 1
            """);

        if (longTerms.Length > 0)
        {
            var ftsExpr = string.Join(" ", longTerms.Select(static t => $"\"{t.Replace("\"", "\"\"", StringComparison.Ordinal)}\""));
            sql.Append("\nAND d.rowid IN (SELECT rowid FROM knowledge_fts WHERE knowledge_fts MATCH $fts)");
            cmd.Parameters.AddWithValue("$fts", ftsExpr);
        }

        for (var i = 0; i < shortTerms.Length; i++)
        {
            var paramName = $"$like{i}";
            sql.Append($"""

                AND (
                    d.title LIKE {paramName} ESCAPE '\'
                    OR d.one_line_summary LIKE {paramName} ESCAPE '\'
                    OR d.tags LIKE {paramName} ESCAPE '\'
                    OR d.body_md LIKE {paramName} ESCAPE '\'
                )
                """);
            cmd.Parameters.AddWithValue(paramName, $"%{EscapeLike(shortTerms[i])}%");
        }

        sql.Append("\nORDER BY CASE WHEN d.kind = 'note' THEN 0 ELSE 1 END, d.published_at DESC\nLIMIT $limit;");
        cmd.Parameters.Add("$limit", SqliteType.Integer).Value = limit;
        cmd.CommandText = sql.ToString();
        return cmd;
    }

    private static string ResolveDatabasePath(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".knowledge-mcp",
                "knowledge.sqlite");
        }

        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(endpoint));
    }

    private static string EscapeLike(string value) =>
        value
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
}
