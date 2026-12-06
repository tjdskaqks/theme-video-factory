using System.Globalization;
using System.Text.Json;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Ingestion;

public sealed class WikimediaCommonsArchiveAdapter : IArchiveSourceAdapter, IDisposable
{
    public const int MaxAllowedConcurrency = 3;

    private readonly HttpClient _httpClient;
    private readonly string _contactUserAgent;
    private readonly SemaphoreSlim _concurrencyGate;

    public WikimediaCommonsArchiveAdapter(
        HttpClient httpClient,
        string contactUserAgent,
        int maxConcurrency = MaxAllowedConcurrency)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

        if (!HasContactInfo(contactUserAgent))
        {
            throw new ArgumentException(
                "WikimediaUserAgentPolicyViolation: User-Agent must include a contact URL (http/https) or email (@).",
                nameof(contactUserAgent));
        }

        if (maxConcurrency is < 1 or > MaxAllowedConcurrency)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxConcurrency),
                maxConcurrency,
                $"Wikimedia Commons concurrent requests must be between 1 and {MaxAllowedConcurrency}.");
        }

        _contactUserAgent = contactUserAgent.Trim();
        _concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    public string Provider => "wikimedia-commons";

    public async Task<ArchiveFetchResult> FetchCandidatesAsync(
        ArchiveSourceSpec source,
        string query,
        int maxItems,
        CancellationToken cancellationToken)
    {
        await _concurrencyGate.WaitAsync(cancellationToken);
        try
        {
            var limit = Math.Max(1, maxItems);
            var url = $"{source.Endpoint.TrimEnd('/')}?action=query&format=json&formatversion=2&generator=search&gsrnamespace=6&gsrsearch={Uri.EscapeDataString(query)}&gsrlimit={limit}&prop=imageinfo&iiprop=url|extmetadata";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", _contactUserAgent);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (HttpStreamHelper.IsClientOrRateLimitError(response.StatusCode))
            {
                return new ArchiveFetchResult(
                    ArchiveFetchStatus.RateLimitedOrRejected,
                    [],
                    (int)response.StatusCode,
                    $"Wikimedia Commons rejected request with HTTP {(int)response.StatusCode}; retry skipped.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ArchiveFetchResult(ArchiveFetchStatus.Failed, [], (int)response.StatusCode, "Wikimedia Commons query failed.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var payload = await JsonSerializer.DeserializeAsync(stream, ArchiveJsonContext.Default.WikimediaSearchResponse, cancellationToken);
            if (payload?.Query?.Pages is null || payload.Query.Pages.Length == 0)
            {
                return new ArchiveFetchResult(ArchiveFetchStatus.Success, []);
            }

            var candidates = new List<AssetCandidate>();
            foreach (var page in payload.Query.Pages)
            {
                var info = page.ImageInfo?.FirstOrDefault();
                if (info is null || string.IsNullOrWhiteSpace(info.Url))
                {
                    continue;
                }

                var rawLicense = info.ExtMetadata?.LicenseShortName?.Value ?? string.Empty;
                var isPd = rawLicense.Contains("CC0", StringComparison.OrdinalIgnoreCase) ||
                           rawLicense.Contains("Public domain", StringComparison.OrdinalIgnoreCase);

                candidates.Add(new AssetCandidate(
                    Provider: Provider,
                    ExternalId: page.PageId.ToString(CultureInfo.InvariantCulture),
                    Title: string.IsNullOrWhiteSpace(page.Title) ? $"Wikimedia File {page.PageId}" : page.Title,
                    CreatorOrInstitution: info.ExtMetadata?.Artist?.Value ?? "Wikimedia Commons Contributor",
                    RawLicense: rawLicense,
                    IsPublicDomain: isPd,
                    SourceUrl: info.DescriptionUrl ?? info.Url,
                    MediaDownloadUrl: info.Url,
                    MediaExtension: Path.GetExtension(new Uri(info.Url).AbsolutePath) is { Length: > 1 } ext ? ext : ".jpg"));
            }

            return new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates);
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    public async Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(candidate.MediaDownloadUrl))
        {
            throw new InvalidOperationException($"Candidate '{candidate.ExternalId}' has no MediaDownloadUrl.");
        }

        await _concurrencyGate.WaitAsync(cancellationToken);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, candidate.MediaDownloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", _contactUserAgent);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (HttpStreamHelper.IsClientOrRateLimitError(response.StatusCode))
            {
                throw new HttpRequestException($"Wikimedia media returned {(int)response.StatusCode}.", null, response.StatusCode);
            }

            response.EnsureSuccessStatusCode();
            await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var startPos = destination.CanSeek ? destination.Position : 0;
            await sourceStream.CopyToAsync(destination, 16_384, cancellationToken);
            return destination.CanSeek ? destination.Position - startPos : response.Content.Headers.ContentLength ?? 0;
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    public void Dispose() => _concurrencyGate.Dispose();

    private static bool HasContactInfo(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return false;
        }

        return userAgent.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains('@', StringComparison.Ordinal);
    }
}
