using System.Net;
using System.Text;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Themes;
using ThemeVideoFactory.Core.Workers;

namespace ThemeVideoFactory.Tests;

public sealed class WorkerPoliciesTests
{
    [Fact]
    public void PdfParsingRouter_RejectsMarkerCpuStandalone_AndRoutesSimpleVsComplexPages()
    {
        var rejected = PdfParsingRouter.ValidateEngineConfig("marker-cpu");
        Assert.IsType<PdfPageRouteOutcome.RejectedUnsupportedMode>(rejected);

        var primary = PdfParsingRouter.RoutePage(pageNumber: 1, hasEmbeddedText: true, extractedCharCount: 850, hasComplexTableOrScan: false);
        Assert.IsType<PdfPageRouteOutcome.PrimaryPyMuPdf4Llm>(primary);

        var scanned = PdfParsingRouter.RoutePage(pageNumber: 2, hasEmbeddedText: false, extractedCharCount: 12, hasComplexTableOrScan: false);
        Assert.IsType<PdfPageRouteOutcome.FallbackGeminiFlash>(scanned);

        var complexTable = PdfParsingRouter.RoutePage(pageNumber: 3, hasEmbeddedText: true, extractedCharCount: 600, hasComplexTableOrScan: true);
        Assert.IsType<PdfPageRouteOutcome.FallbackGeminiFlash>(complexTable);
    }

    [Fact]
    public void TtsCacheKeyBuilder_ComputesDeterministicSha256FromTextProviderVoiceAndRate()
    {
        var key1 = TtsCacheKeyBuilder.ComputeSha256("안녕하세요", "google-cloud-tts", "ko-KR-Chirp3-HD-Aoede", 1.03);
        var key2 = TtsCacheKeyBuilder.ComputeSha256("안녕하세요", "google-cloud-tts", "ko-KR-Chirp3-HD-Aoede", 1.03);
        var differentRate = TtsCacheKeyBuilder.ComputeSha256("안녕하세요", "google-cloud-tts", "ko-KR-Chirp3-HD-Aoede", 1.05);
        var differentVoice = TtsCacheKeyBuilder.ComputeSha256("안녕하세요", "google-cloud-tts", "ko-KR-Chirp3-HD-Charon", 1.03);

        Assert.Equal(64, key1.Length);
        Assert.Equal(key1, key2);
        Assert.NotEqual(key1, differentRate);
        Assert.NotEqual(key1, differentVoice);
    }

    [Fact]
    public void BuiltInThemes_UseChirp3HdForArtHistory_AndBatchDiscountFallbackForItDeepdive()
    {
        var art = LoadBuiltInTheme("art-history");
        Assert.Equal("google-cloud-tts", art.Audio.TtsProvider);
        Assert.StartsWith("ko-KR-Chirp3-HD-", art.Audio.VoiceName, StringComparison.Ordinal);

        var it = LoadBuiltInTheme("it-deepdive");
        Assert.Equal("gemini-flash-tts", it.Audio.TtsProvider);
        Assert.True(it.Audio.BatchDiscountEnabled);
        Assert.Equal("google-cloud-tts", it.Audio.FallbackTtsProvider);
        Assert.StartsWith("ko-KR-Chirp3-HD-", it.Audio.FallbackVoiceName, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalMediaToolingPolicy_EnforcesQsvFallback_PyAv1810Pin_AndYtDlpNodeRuntime()
    {
        var qsvArgs = LocalMediaToolingPolicy.BuildFfmpegVideoEncodeArgs(qsvAvailable: true, "in.mp4", "out.mp4");
        Assert.Contains("h264_qsv", qsvArgs);

        var cpuArgs = LocalMediaToolingPolicy.BuildFfmpegVideoEncodeArgs(qsvAvailable: false, "in.mp4", "out.mp4");
        Assert.Contains("libx264", cpuArgs);

        var okWhisper = LocalMediaToolingPolicy.ValidateWhisperEnvironment("18.1.0", "int8");
        Assert.True(okWhisper.IsValid);

        var badWhisper = LocalMediaToolingPolicy.ValidateWhisperEnvironment("12.3.0", "int8");
        Assert.False(badWhisper.IsValid);
        Assert.Contains(badWhisper.Errors, static e => e.Contains("18.1.0", StringComparison.Ordinal));

        var ytArgs = LocalMediaToolingPolicy.BuildYtDlpArgs("https://example.org/watch?v=1", "out/%(id)s.%(ext)s");
        var runtimeIdx = ytArgs.ToList().IndexOf("--js-runtimes");
        Assert.True(runtimeIdx >= 0 && runtimeIdx + 1 < ytArgs.Count);
        Assert.Equal("node", ytArgs[runtimeIdx + 1]);
    }

    [Fact]
    public async Task WikimediaCommonsAdapter_EnforcesContactUserAgent_MaxConcurrency3_AndCc0OnlyLicense()
    {
        using var dummyClient = new HttpClient(new ConcurrencyTrackingHandler());

        Assert.Throws<ArgumentException>(() => new WikimediaCommonsArchiveAdapter(dummyClient, "NoContactBot/1.0"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WikimediaCommonsArchiveAdapter(dummyClient, "ThemeVideoFactory/1.0 (mailto:ops@example.org)", maxConcurrency: 4));

        var trackingHandler = new ConcurrencyTrackingHandler();
        using var client = new HttpClient(trackingHandler);
        var adapter = new WikimediaCommonsArchiveAdapter(client, "ThemeVideoFactory/1.0 (https://example.org/contact; ops@example.org)", maxConcurrency: 3);
        var source = new ArchiveSourceSpec("wikimedia-commons", "https://commons.wikimedia.org/w/api.php", "architecture", "cc0");

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => adapter.FetchCandidatesAsync(source, "architecture", 2, CancellationToken.None))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, static r => Assert.Equal(ArchiveFetchStatus.Success, r.Status));
        Assert.InRange(trackingHandler.PeakConcurrency, 1, 3);
        Assert.All(trackingHandler.ObservedUserAgents, static ua => Assert.Contains("ops@example.org", ua, StringComparison.Ordinal));

        var cc0 = LicenseGate.Evaluate(new AssetCandidate("wikimedia-commons", "File:A.jpg", "Dome", "Author", "CC0", true, "https://commons.wikimedia.org/wiki/File:A.jpg"));
        Assert.True(cc0.IsAllowed);

        var shareAlike = LicenseGate.Evaluate(new AssetCandidate("wikimedia-commons", "File:B.jpg", "Bridge", "Author", "CC BY-SA 4.0", false, "https://commons.wikimedia.org/wiki/File:B.jpg"));
        Assert.False(shareAlike.IsAllowed);
        Assert.Equal(LicenseRejectReason.CopyleftOrCommercialRestriction, shareAlike.RejectReason);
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

    private sealed class ConcurrencyTrackingHandler : HttpMessageHandler
    {
        private int _inFlight;
        private int _peak;
        private readonly Lock _uaLock = new();
        public List<string> ObservedUserAgents { get; } = [];
        public int PeakConcurrency => Volatile.Read(ref _peak);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _inFlight);
            UpdatePeak(current);

            lock (_uaLock)
            {
                ObservedUserAgents.Add(request.Headers.UserAgent.ToString());
            }

            try
            {
                await Task.Delay(35, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"query":{"pages":[]}}""", Encoding.UTF8, "application/json")
                };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private void UpdatePeak(int candidate)
        {
            int initial;
            do
            {
                initial = Volatile.Read(ref _peak);
                if (candidate <= initial)
                {
                    return;
                }
            } while (Interlocked.CompareExchange(ref _peak, candidate, initial) != initial);
        }
    }
}
