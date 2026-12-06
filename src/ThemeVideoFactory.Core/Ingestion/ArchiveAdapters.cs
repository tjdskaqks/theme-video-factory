using System.Net;
using System.Text.Json;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Ingestion;

public static class SharedHttpClientFactory
{
    public static HttpClient Create(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ThemeVideoFactory/1.0 (+local-archive-client)");
        return client;
    }
}

internal static class HttpStreamHelper
{
    public static bool IsClientOrRateLimitError(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return statusCode == HttpStatusCode.TooManyRequests || (code >= 400 && code < 500);
    }

    public static async Task<long> StreamUrlToAsync(
        HttpClient httpClient,
        string url,
        Stream destination,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (IsClientOrRateLimitError(response.StatusCode))
        {
            throw new HttpRequestException($"Archive media returned {(int)response.StatusCode} ({response.StatusCode}).", null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();
        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var startPos = destination.CanSeek ? destination.Position : 0;
        await sourceStream.CopyToAsync(destination, 16_384, cancellationToken);
        return destination.CanSeek ? destination.Position - startPos : response.Content.Headers.ContentLength ?? 0;
    }
}

public sealed class MetMuseumArchiveAdapter(HttpClient httpClient) : IArchiveSourceAdapter
{
    public string Provider => "met-open-access";

    public Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
        => FetchCandidatesWithOffsetAsync(source, query, maxItems, offset: 0, cancellationToken);

    public async Task<ArchiveFetchResult> FetchCandidatesWithOffsetAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        int offset,
        CancellationToken cancellationToken)
    {
        var limit = Math.Max(1, maxItems);
        var safeOffset = Math.Max(0, offset);
        var searchBase = ResolveSearchEndpoint(source.Endpoint);
        var objectBase = ResolveObjectEndpoint(source);
        var searchUrl = $"{searchBase}?hasImages=true&isPublicDomain=true&q={Uri.EscapeDataString(query)}&offset={safeOffset}&limit={limit}";

        using var searchResp = await httpClient.GetAsync(searchUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (HttpStreamHelper.IsClientOrRateLimitError(searchResp.StatusCode))
        {
            return new ArchiveFetchResult(
                ArchiveFetchStatus.RateLimitedOrRejected,
                [],
                (int)searchResp.StatusCode,
                $"Met search rejected with HTTP {(int)searchResp.StatusCode}; retry skipped.");
        }

        if (!searchResp.IsSuccessStatusCode)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Failed, [], (int)searchResp.StatusCode, "Met search failed.");
        }

        await using var searchStream = await searchResp.Content.ReadAsStreamAsync(cancellationToken);
        var search = await JsonSerializer.DeserializeAsync(searchStream, ArchiveJsonContext.Default.MetSearchResponse, cancellationToken);
        if (search?.ObjectIds is null || search.ObjectIds.Length == 0)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Success, []);
        }

        var candidates = new List<AssetCandidate>();
        foreach (var id in search.ObjectIds.Take(limit))
        {
            var objectUrl = $"{objectBase}/{id}";
            using var objResp = await httpClient.GetAsync(objectUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (HttpStreamHelper.IsClientOrRateLimitError(objResp.StatusCode))
            {
                return new ArchiveFetchResult(
                    ArchiveFetchStatus.RateLimitedOrRejected,
                    candidates,
                    (int)objResp.StatusCode,
                    $"Met object {id} rejected with HTTP {(int)objResp.StatusCode}; retry skipped.");
            }

            if (!objResp.IsSuccessStatusCode)
            {
                continue;
            }

            await using var objStream = await objResp.Content.ReadAsStreamAsync(cancellationToken);
            var obj = await JsonSerializer.DeserializeAsync(objStream, ArchiveJsonContext.Default.MetObjectResponse, cancellationToken);
            if (obj is null || string.IsNullOrWhiteSpace(obj.PrimaryImage))
            {
                continue;
            }

            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: obj.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Title: string.IsNullOrWhiteSpace(obj.Title) ? $"Met Object {obj.ObjectId}" : obj.Title,
                CreatorOrInstitution: string.IsNullOrWhiteSpace(obj.ArtistDisplayName) ? "The Metropolitan Museum of Art" : obj.ArtistDisplayName,
                RawLicense: obj.IsPublicDomain ? "CC0" : "Restricted",
                IsPublicDomain: obj.IsPublicDomain,
                SourceUrl: obj.ObjectUrl ?? objectUrl,
                MediaDownloadUrl: obj.PrimaryImage,
                MediaExtension: ".jpg"));
        }

        return new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates);
    }

    public Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl))
        {
            throw new InvalidOperationException($"Candidate '{candidate.ExternalId}' has no MediaDownloadUrl.");
        }

        return HttpStreamHelper.StreamUrlToAsync(httpClient, candidate.MediaDownloadUrl, destination, cancellationToken);
    }

    private static string ResolveSearchEndpoint(string configuredEndpoint)
    {
        var trimmed = configuredEndpoint.TrimEnd('/');
        if (trimmed.EndsWith("/search", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return $"{trimmed}/search";
    }

    private static string ResolveObjectEndpoint(ArchiveSourceSpec source)
    {
        if (!string.IsNullOrWhiteSpace(source.ObjectEndpoint))
        {
            return source.ObjectEndpoint.TrimEnd('/');
        }

        if (Uri.TryCreate(source.Endpoint, UriKind.Absolute, out var uri))
        {
            return $"{uri.Scheme}://{uri.Authority}/public/collection/v1/objects";
        }

        return "https://collectionapi.metmuseum.org/public/collection/v1/objects";
    }
}

public readonly record struct IiifCropRegion(string Value)
{
    public static IiifCropRegion Full => new("full");
    public static IiifCropRegion Square => new("square");

    public static IiifCropRegion Percentage(int x, int y, int width, int height)
        => new($"pct:{x},{y},{width},{height}");

    public static IiifCropRegion Pixels(int x, int y, int width, int height)
        => new($"{x},{y},{width},{height}");
}

public sealed class ArtInstituteChicagoAdapter(HttpClient httpClient) : IArchiveSourceAdapter
{
    public string Provider => "aic-iiif";

    public static string BuildIiifImageUrl(string iiifBaseUrl, string imageId, int widthPx = 1600, IiifCropRegion? crop = null)
    {
        if (string.IsNullOrWhiteSpace(iiifBaseUrl))
        {
            throw new ArgumentException("IIIF base URL must not be empty.", nameof(iiifBaseUrl));
        }

        if (string.IsNullOrWhiteSpace(imageId))
        {
            throw new ArgumentException("IIIF imageId must not be empty.", nameof(imageId));
        }

        var effectiveWidth = Math.Max(1600, widthPx);
        var region = crop is { Value.Length: > 0 } ? crop.Value.Value : IiifCropRegion.Full.Value;
        return $"{iiifBaseUrl.TrimEnd('/')}/{imageId.Trim()}/{region}/{effectiveWidth},/0/default.jpg";
    }

    public async Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var baseUrl = source.Endpoint.TrimEnd('/');
        var searchUrl = $"{baseUrl}/artworks/search?q={Uri.EscapeDataString(query)}&limit={Math.Max(1, maxItems)}&fields=id,title,artist_title,is_public_domain,image_id";

        using var response = await httpClient.GetAsync(searchUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (HttpStreamHelper.IsClientOrRateLimitError(response.StatusCode))
        {
            return new ArchiveFetchResult(
                ArchiveFetchStatus.RateLimitedOrRejected,
                [],
                (int)response.StatusCode,
                $"AIC search rejected with HTTP {(int)response.StatusCode}; retry skipped.");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Failed, [], (int)response.StatusCode, "AIC search failed.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync(stream, ArchiveJsonContext.Default.AicSearchResponse, cancellationToken);
        if (payload?.Data is null || payload.Data.Length == 0)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Success, []);
        }

        var iiifBase = string.IsNullOrWhiteSpace(payload.Config?.IiifUrl)
            ? "https://www.artic.edu/iiif/2"
            : payload.Config.IiifUrl.TrimEnd('/');

        var candidates = new List<AssetCandidate>();
        foreach (var item in payload.Data)
        {
            if (string.IsNullOrWhiteSpace(item.ImageId))
            {
                continue;
            }

            var idStr = item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: idStr,
                Title: string.IsNullOrWhiteSpace(item.Title) ? $"AIC Artwork {idStr}" : item.Title,
                CreatorOrInstitution: string.IsNullOrWhiteSpace(item.ArtistTitle) ? "Art Institute of Chicago" : item.ArtistTitle,
                RawLicense: item.IsPublicDomain ? "CC0" : "Restricted",
                IsPublicDomain: item.IsPublicDomain,
                SourceUrl: $"https://www.artic.edu/artworks/{idStr}",
                MediaDownloadUrl: BuildIiifImageUrl(iiifBase, item.ImageId, widthPx: 1600, crop: IiifCropRegion.Full),
                MediaExtension: ".jpg"));
        }

        return new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates);
    }

    public Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl))
        {
            throw new InvalidOperationException($"Candidate '{candidate.ExternalId}' has no MediaDownloadUrl.");
        }

        return HttpStreamHelper.StreamUrlToAsync(httpClient, candidate.MediaDownloadUrl, destination, cancellationToken);
    }
}

public sealed class EmuseumKoglAdapter(HttpClient httpClient) : IArchiveSourceAdapter
{
    public string Provider => "emuseum-kogl1";

    public async Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var baseUrl = source.Endpoint.TrimEnd('/');
        var url = $"{baseUrl}?name={Uri.EscapeDataString(query)}&numOfRows={Math.Max(1, maxItems)}";

        using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (HttpStreamHelper.IsClientOrRateLimitError(response.StatusCode))
        {
            return new ArchiveFetchResult(
                ArchiveFetchStatus.RateLimitedOrRejected,
                [],
                (int)response.StatusCode,
                $"eMuseum query rejected with HTTP {(int)response.StatusCode}; retry skipped.");
        }

        if (!response.IsSuccessStatusCode)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Failed, [], (int)response.StatusCode, "eMuseum query failed.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var payload = await JsonSerializer.DeserializeAsync(stream, ArchiveJsonContext.Default.EmuseumListResponse, cancellationToken);
        if (payload?.List is null || payload.List.Length == 0)
        {
            return new ArchiveFetchResult(ArchiveFetchStatus.Success, []);
        }

        var candidates = new List<AssetCandidate>();
        foreach (var item in payload.List)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.ImgUri))
            {
                continue;
            }

            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: item.Id,
                Title: string.IsNullOrWhiteSpace(item.NameKr) ? item.Id : item.NameKr,
                CreatorOrInstitution: string.IsNullOrWhiteSpace(item.MuseumName) ? "국립중앙박물관" : item.MuseumName,
                RawLicense: item.KoglType ?? string.Empty,
                IsPublicDomain: false,
                SourceUrl: item.DetailUrl ?? item.ImgUri,
                MediaDownloadUrl: item.ImgUri,
                MediaExtension: ".jpg"));
        }

        return new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates);
    }

    public Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl))
        {
            throw new InvalidOperationException($"Candidate '{candidate.ExternalId}' has no MediaDownloadUrl.");
        }

        return HttpStreamHelper.StreamUrlToAsync(httpClient, candidate.MediaDownloadUrl, destination, cancellationToken);
    }
}

public sealed class LocalCuratedMarkdownAdapter(string themeBaseDirectory) : IArchiveSourceAdapter
{
    public string Provider => "local-curated-md";

    public Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var directory = Path.IsPathRooted(source.Endpoint)
            ? source.Endpoint
            : Path.GetFullPath(Path.Combine(themeBaseDirectory, source.Endpoint));

        if (!Directory.Exists(directory))
        {
            return Task.FromResult(new ArchiveFetchResult(ArchiveFetchStatus.Success, []));
        }

        var candidates = new List<AssetCandidate>();

        // 1. Scan local original illustration images (.jpg, .jpeg, .png, .webp) first for visual storytelling themes
        var imageFiles = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(static f =>
            {
                var ext = Path.GetExtension(f);
                return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase);

        foreach (var imgFile in imageFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stem = Path.GetFileNameWithoutExtension(imgFile);
            if (!string.IsNullOrWhiteSpace(query) &&
                !stem.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: stem,
                Title: stem.Replace('-', ' ').Replace('_', ' '),
                CreatorOrInstitution: "Original Studio Illustration",
                RawLicense: "owned-original",
                IsPublicDomain: false,
                SourceUrl: new Uri(imgFile).AbsoluteUri,
                MediaDownloadUrl: imgFile,
                MediaExtension: Path.GetExtension(imgFile).ToLowerInvariant()));

            if (candidates.Count >= Math.Max(1, maxItems))
            {
                return Task.FromResult(new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates));
            }
        }

        // 2. Scan curated markdown notes
        foreach (var file in Directory.EnumerateFiles(directory, "*.md", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var content = File.ReadAllText(file);
            var meta = ParseFrontMatter(content, Path.GetFileNameWithoutExtension(file));

            if (!string.IsNullOrWhiteSpace(query) &&
                !content.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !meta.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !meta.Tags.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            candidates.Add(new AssetCandidate(
                Provider: Provider,
                ExternalId: meta.Id,
                Title: meta.Title,
                CreatorOrInstitution: meta.Creator,
                RawLicense: meta.License,
                IsPublicDomain: string.Equals(meta.License, "cc0", StringComparison.OrdinalIgnoreCase),
                SourceUrl: new Uri(file).AbsoluteUri,
                MediaDownloadUrl: file,
                MediaExtension: ".md"));

            if (candidates.Count >= Math.Max(1, maxItems))
            {
                break;
            }
        }

        return Task.FromResult(new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates));
    }

    public async Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl) || !File.Exists(candidate.MediaDownloadUrl))
        {
            throw new FileNotFoundException("Local curated markdown asset not found.", candidate.MediaDownloadUrl);
        }

        await using var sourceStream = new FileStream(
            candidate.MediaDownloadUrl,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 16_384,
            useAsync: true);

        await sourceStream.CopyToAsync(destination, 16_384, cancellationToken);
        return sourceStream.Length;
    }

    private static (string Id, string Title, string Creator, string License, string Tags) ParseFrontMatter(string markdown, string fallbackId)
    {
        var id = fallbackId;
        var title = fallbackId;
        var creator = "Original Author";
        var license = "owned-original";
        var tags = string.Empty;

        var inFrontMatter = false;
        var seenFirstFence = false;

        foreach (var rawLine in markdown.AsSpan().EnumerateLines())
        {
            var trimmed = rawLine.Trim();
            if (trimmed.SequenceEqual("---"))
            {
                if (!seenFirstFence)
                {
                    seenFirstFence = true;
                    inFrontMatter = true;
                    continue;
                }

                break;
            }

            if (!inFrontMatter)
            {
                continue;
            }

            var colon = trimmed.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = trimmed[..colon].Trim();
            var value = trimmed[(colon + 1)..].Trim().Trim('"').Trim('\'').ToString();
            if (key.Equals("id", StringComparison.OrdinalIgnoreCase)) id = value;
            else if (key.Equals("title", StringComparison.OrdinalIgnoreCase)) title = value;
            else if (key.Equals("creator", StringComparison.OrdinalIgnoreCase)) creator = value;
            else if (key.Equals("license", StringComparison.OrdinalIgnoreCase)) license = value;
            else if (key.Equals("tags", StringComparison.OrdinalIgnoreCase)) tags = value;
        }

        return (id, title, creator, license, tags);
    }
}
