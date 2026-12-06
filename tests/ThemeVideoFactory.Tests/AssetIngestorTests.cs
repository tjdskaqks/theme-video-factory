using System.Net;
using System.Text;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class AssetIngestorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-ingest-tests-{Guid.NewGuid():N}");

    public AssetIngestorTests()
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
    public async Task IngestAsync_StreamsLarge128KbAsset_BlocksBadLicensesWithoutDownloading_AndSkipsDuplicates()
    {
        var dbPath = Path.Combine(_tempRoot, "factory.sqlite");
        var mediaDir = Path.Combine(_tempRoot, "media");
        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync();

        var largePayloadSize = 131_072; // 128 KB (> 85 KB LOH threshold)
        var fakeAdapter = new FakeArchiveAdapter(
            provider: "met-open-access",
            candidates:
            [
                new AssetCandidate("met-open-access", "met-100", "Starry Study", "Van Gogh", "CC0", true, "https://met.org/100", "https://met.org/100.jpg"),
                new AssetCandidate("met-open-access", "met-200", "ShareAlike Photo", "Author", "CC BY-SA 4.0", true, "https://met.org/200", "https://met.org/200.jpg"),
                new AssetCandidate("emuseum-kogl1", "em-300", "Restricted Relic", "국립중앙박물관", "kogl-type-3", false, "https://emuseum.go.kr/300", "https://emuseum.go.kr/300.jpg")
            ],
            payloadSizeBytes: largePayloadSize);

        var theme = CreateTestTheme("art-history", [new ArchiveSourceSpec("met-open-access", "https://met.org", "impressionism", "cc0")]);
        var ingestor = new AssetIngestor([fakeAdapter], store);

        var firstReport = await ingestor.IngestAsync(theme, "impressionism", mediaDir);

        Assert.Equal(1, firstReport.StoredCount);
        Assert.Equal(2, firstReport.RejectedByLicenseCount);
        Assert.Equal(0, firstReport.SkippedDuplicateCount);
        Assert.Equal(["met-100"], fakeAdapter.DownloadedIds);

        var saved = Assert.Single(await store.GetAssetsByThemeAsync("art-history"));
        Assert.Equal(largePayloadSize, saved.ByteLength);
        Assert.True(File.Exists(saved.LocalPath));
        Assert.Equal(largePayloadSize, new FileInfo(saved.LocalPath).Length);

        // Idempotent re-ingest skips already stored asset without re-downloading
        var secondReport = await ingestor.IngestAsync(theme, "impressionism", mediaDir);

        Assert.Equal(0, secondReport.StoredCount);
        Assert.Equal(1, secondReport.SkippedDuplicateCount);
        Assert.Single(fakeAdapter.DownloadedIds);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task MetMuseumAdapter_DoesNotRetryOn429Or4xx_AndReportsRateLimitedOrRejected(HttpStatusCode statusCode)
    {
        var handler = new CountingHttpHandler(_ => new HttpResponseMessage(statusCode));
        using var client = new HttpClient(handler);
        var adapter = new MetMuseumArchiveAdapter(client);
        var source = new ArchiveSourceSpec(
            "met-open-access",
            "https://collectionapi.metmuseum.org/public/collection/v1.1/search",
            "monet",
            "cc0",
            "https://collectionapi.metmuseum.org/public/collection/v1/objects");

        var result = await adapter.FetchCandidatesAsync(source, "monet", 5, CancellationToken.None);

        Assert.Equal(ArchiveFetchStatus.RateLimitedOrRejected, result.Status);
        Assert.Equal((int)statusCode, result.HttpStatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task ArchiveAdapters_ParseMetAicAndEmuseumJsonPayloadsWithSourceGenerator()
    {
        var requestedUrls = new List<string>();
        var handler = new CountingHttpHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requestedUrls.Add(url);
            if (url.Contains("/v1.1/search", StringComparison.Ordinal) && url.Contains("metmuseum", StringComparison.Ordinal))
            {
                return JsonResponse("""{"total":1,"objectIDs":[436535]}""");
            }

            if (url.Contains("/v1/objects/436535", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "objectID": 436535,
                      "isPublicDomain": true,
                      "title": "Wheat Field with Cypresses",
                      "artistDisplayName": "Vincent van Gogh",
                      "primaryImage": "https://images.metmuseum.org/436535.jpg",
                      "objectURL": "https://www.metmuseum.org/art/collection/search/436535"
                    }
                    """);
            }

            if (url.Contains("artic.edu", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "config": { "iiif_url": "https://www.artic.edu/iiif/2" },
                      "data": [
                        {
                          "id": 16568,
                          "title": "Water Lilies",
                          "artist_title": "Claude Monet",
                          "is_public_domain": true,
                          "image_id": "abc-123"
                        }
                      ]
                    }
                    """);
            }

            if (url.Contains("emuseum.go.kr", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "list": [
                        {
                          "id": "PS01001001",
                          "nameKr": "청자 상감운학문 매병",
                          "museumName": "국립중앙박물관",
                          "koglType": "제1유형",
                          "imgUri": "https://www.emuseum.go.kr/img/ps01.jpg",
                          "detailUrl": "https://www.emuseum.go.kr/detail?id=PS01001001"
                        }
                      ]
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new HttpClient(handler);

        var met = await new MetMuseumArchiveAdapter(client).FetchCandidatesAsync(
            new ArchiveSourceSpec(
                "met-open-access",
                "https://collectionapi.metmuseum.org/public/collection/v1.1/search",
                "van gogh",
                "cc0",
                "https://collectionapi.metmuseum.org/public/collection/v1/objects"),
            "van gogh",
            5,
            CancellationToken.None);
        Assert.Equal(ArchiveFetchStatus.Success, met.Status);
        var metItem = Assert.Single(met.Candidates);
        Assert.True(LicenseGate.Evaluate(metItem).IsAllowed);
        Assert.Contains(requestedUrls, static u => u.Contains("/public/collection/v1.1/search?hasImages=true&isPublicDomain=true&q=van%20gogh&offset=0&limit=5", StringComparison.Ordinal));
        Assert.Contains(requestedUrls, static u => u.Equals("https://collectionapi.metmuseum.org/public/collection/v1/objects/436535", StringComparison.Ordinal));

        var aic = await new ArtInstituteChicagoAdapter(client).FetchCandidatesAsync(
            new ArchiveSourceSpec("aic-iiif", "https://api.artic.edu/api/v1", "monet", "cc0"),
            "monet",
            5,
            CancellationToken.None);
        Assert.Equal(ArchiveFetchStatus.Success, aic.Status);
        var aicItem = Assert.Single(aic.Candidates);
        Assert.Equal("https://www.artic.edu/iiif/2/abc-123/full/1600,/0/default.jpg", aicItem.MediaDownloadUrl);
        Assert.True(LicenseGate.Evaluate(aicItem).IsAllowed);

        var emuseum = await new EmuseumKoglAdapter(client).FetchCandidatesAsync(
            new ArchiveSourceSpec("emuseum-kogl1", "https://www.emuseum.go.kr/openapi/relic/list", "청자", "kogl-type-1"),
            "청자",
            5,
            CancellationToken.None);
        Assert.Equal(ArchiveFetchStatus.Success, emuseum.Status);
        var emItem = Assert.Single(emuseum.Candidates);
        var emVerdict = LicenseGate.Evaluate(emItem);
        Assert.True(emVerdict.IsAllowed);
        Assert.Contains("공공누리 제1유형(출처표시)", emVerdict.RequiredAttribution);
    }

    [Fact]
    public void ArtInstituteChicagoAdapter_BuildIiifImageUrl_EnforcesMinimum1600PxAndSupportsRegionCrop()
    {
        var clamped = ArtInstituteChicagoAdapter.BuildIiifImageUrl("https://www.artic.edu/iiif/2", "img-1", widthPx: 843);
        Assert.Equal("https://www.artic.edu/iiif/2/img-1/full/1600,/0/default.jpg", clamped);

        var pctCrop = ArtInstituteChicagoAdapter.BuildIiifImageUrl(
            "https://www.artic.edu/iiif/2/",
            "img-1",
            widthPx: 1920,
            crop: IiifCropRegion.Percentage(20, 0, 60, 100));
        Assert.Equal("https://www.artic.edu/iiif/2/img-1/pct:20,0,60,100/1920,/0/default.jpg", pctCrop);

        var pixelCrop = ArtInstituteChicagoAdapter.BuildIiifImageUrl(
            "https://www.artic.edu/iiif/2",
            "img-1",
            widthPx: 1600,
            crop: IiifCropRegion.Pixels(100, 120, 800, 900));
        Assert.Equal("https://www.artic.edu/iiif/2/img-1/100,120,800,900/1600,/0/default.jpg", pixelCrop);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private ThemeManifest CreateTestTheme(string id, IReadOnlyList<ArchiveSourceSpec> sources) =>
        new(
            SchemaVersion: 1,
            Id: id,
            DisplayName: "Test Theme",
            Language: "ko-KR",
            ThemeDirectory: _tempRoot,
            Persona: new PersonaSpec("Curator", "Analytical", "Context"),
            Sources: sources,
            HumanReview: new HumanReviewSpec(true, true, 80),
            Outputs: new OutputsSpec(
                new VideoFormatSpec(true, 58, "9:16", 5),
                new VideoFormatSpec(true, 600, "16:9", 12),
                true),
            Rendering: new RenderingSpec("hyperframes", "remotion", "./templates", "./prompts", 50, ["filter:blur", "backdrop-filter"]),
            Audio: new AudioSpec("google-cloud-tts", "ko-KR-Neural2-C", 1.0, "faster-whisper-int8"));

    private sealed class FakeArchiveAdapter(string provider, IReadOnlyList<AssetCandidate> candidates, int payloadSizeBytes) : IArchiveSourceAdapter
    {
        public string Provider { get; } = provider;
        public List<string> DownloadedIds { get; } = [];

        public Task<ArchiveFetchResult> FetchCandidatesAsync(ArchiveSourceSpec source, string query, int maxItems, CancellationToken cancellationToken) =>
            Task.FromResult(new ArchiveFetchResult(ArchiveFetchStatus.Success, candidates));

        public async Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
        {
            DownloadedIds.Add(candidate.ExternalId);
            await using var sourceStream = new SyntheticChunkStream(payloadSizeBytes);
            await sourceStream.CopyToAsync(destination, 16_384, cancellationToken);
            return payloadSizeBytes;
        }
    }

    private sealed class SyntheticChunkStream(int totalBytes) : Stream
    {
        private readonly int _totalBytes = totalBytes;
        private int _remaining = totalBytes;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _totalBytes;
        public override long Position { get => _totalBytes - _remaining; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var toWrite = Math.Min(_remaining, count);
            if (toWrite <= 0) return 0;
            buffer.AsSpan(offset, toWrite).Fill(0x5A);
            _remaining -= toWrite;
            return toWrite;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var toWrite = Math.Min(_remaining, buffer.Length);
            if (toWrite <= 0) return ValueTask.FromResult(0);
            buffer.Span[..toWrite].Fill(0x5A);
            _remaining -= toWrite;
            return ValueTask.FromResult(toWrite);
        }
    }

    private sealed class CountingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }
}
