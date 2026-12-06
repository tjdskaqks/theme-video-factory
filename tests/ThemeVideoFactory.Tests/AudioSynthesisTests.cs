using System.Net;
using System.Text;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Storyboards;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Tests;

public sealed class AudioSynthesisTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-audio-tests-{Guid.NewGuid():N}");

    public AudioSynthesisTests()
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
    public async Task TtsOrchestrator_UsesSha256Cache_SkipsDuplicateSynthesis_AndMeasuresWavDuration()
    {
        var fakeAdapter = new FakeLocalTtsAdapter("supertonic3-onnx", durationSec: 2.5);
        var orchestrator = new TtsOrchestrator([fakeAdapter]);
        var storyboard = CreateSampleStoryboard(
        [
            "동일한 훅 문장입니다.",
            "두 번째 컷 해설입니다.",
            "동일한 훅 문장입니다."
        ]);
        var audioSpec = new AudioSpec("supertonic3-onnx", "ko-narrator-v3", 1.0, "faster-whisper-int8");

        var manifest = await orchestrator.SynthesizeStoryboardAsync(
            storyboard,
            audioSpec,
            Path.Combine(_tempRoot, "cache"),
            Path.Combine(_tempRoot, "audio"));

        Assert.Equal(3, manifest.Cuts.Count);
        Assert.Equal(2, manifest.SynthesizedCount);
        Assert.Equal(1, manifest.CacheHitCount);
        Assert.Equal(2, fakeAdapter.CallCount);
        Assert.True(manifest.Cuts[2].FromCache);
        Assert.InRange(manifest.TotalDurationSec, 7.4, 7.6);
        Assert.All(manifest.Cuts, static c => Assert.True(File.Exists(c.AudioPath)));
    }

    [Fact]
    public async Task TtsOrchestrator_FallsBackToLocalSupertonic_WhenPrimaryCloudKeyIsMissing()
    {
        using var client = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        var google = new GoogleCloudTtsAdapter(client, static () => null);
        var local = new FakeLocalTtsAdapter("supertonic3-onnx", durationSec: 1.5);
        var orchestrator = new TtsOrchestrator([google, local]);

        var storyboard = CreateSampleStoryboard(["무료 키가 없어도 로컬 Supertonic으로 폴백됩니다."]);
        var audioSpec = new AudioSpec(
            "google-cloud-tts",
            "ko-KR-Chirp3-HD-Aoede",
            1.03,
            "faster-whisper-int8",
            FallbackTtsProvider: "supertonic3-onnx",
            FallbackVoiceName: "ko-narrator-v3");

        var manifest = await orchestrator.SynthesizeStoryboardAsync(
            storyboard,
            audioSpec,
            Path.Combine(_tempRoot, "cache"),
            Path.Combine(_tempRoot, "audio"));

        var cut = Assert.Single(manifest.Cuts);
        Assert.Equal("supertonic3-onnx", cut.ProviderUsed);
        Assert.Equal(1, local.CallCount);
        Assert.NotEmpty(manifest.Notes);
    }

    [Fact]
    public async Task CloudTtsAdapters_ReturnMissingCredentialsWithoutKey_AndSynthesizeWhenKeysProvided()
    {
        var seenRequests = new List<(string Url, string? AzureKey, string Body)>();
        var sampleWavBytes = await BuildSampleWavBytesAsync(1.0);
        var base64Wav = Convert.ToBase64String(sampleWavBytes);

        using var client = new HttpClient(new AsyncStubHttpHandler(async (req, ct) =>
        {
            var body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct);
            var azureKey = req.Headers.TryGetValues("Ocp-Apim-Subscription-Key", out var vals) ? vals.FirstOrDefault() : null;
            seenRequests.Add((req.RequestUri!.AbsoluteUri, azureKey, body));

            if (req.RequestUri.Host.Contains("googleapis.com", StringComparison.Ordinal) && req.RequestUri.AbsolutePath.Contains("text:synthesize", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"audioContent":"{{base64Wav}}"}""", Encoding.UTF8, "application/json")
                };
            }

            if (req.RequestUri.Host.Contains("tts.speech.microsoft.com", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(sampleWavBytes)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$$"""{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"audio/wav","data":"{{{base64Wav}}}"}}]}}]}""", Encoding.UTF8, "application/json")
            };
        }));

        // 1. Missing credentials checks
        var missingGoogle = await new GoogleCloudTtsAdapter(client, static () => null)
            .SynthesizeToFileAsync(new TtsSynthesisRequest("안녕", "google-cloud-tts", "ko-KR-Chirp3-HD-Aoede", 1.0), Path.Combine(_tempRoot, "g0.wav"), CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.MissingCredentials, missingGoogle.Status);
        Assert.Contains("GOOGLE_CLOUD_TTS_API_KEY", missingGoogle.Message);

        var missingAzure = await new AzureSpeechF0TtsAdapter(client, static () => null, static () => null)
            .SynthesizeToFileAsync(new TtsSynthesisRequest("안녕", "azure-speech-f0", "ko-KR-SunHiNeural", 1.0), Path.Combine(_tempRoot, "a0.wav"), CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.MissingCredentials, missingAzure.Status);
        Assert.Contains("AZURE_SPEECH_KEY", missingAzure.Message);

        var missingGemini = await new GeminiFlashTtsAdapter(client, static () => null)
            .SynthesizeToFileAsync(new TtsSynthesisRequest("안녕", "gemini-flash-tts", "Kore", 1.0, BatchDiscountEnabled: true), Path.Combine(_tempRoot, "m0.wav"), CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.MissingCredentials, missingGemini.Status);
        Assert.Contains("GEMINI_API_KEY", missingGemini.Message);

        // 2. With keys provided
        var gOut = Path.Combine(_tempRoot, "g1.wav");
        var okGoogle = await new GoogleCloudTtsAdapter(client, static () => "test-g-key")
            .SynthesizeToFileAsync(new TtsSynthesisRequest("테스트", "google-cloud-tts", "ko-KR-Chirp3-HD-Aoede", 1.03), gOut, CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.Success, okGoogle.Status);
        Assert.InRange(WavDurationReader.ReadDurationSeconds(gOut), 0.9, 1.1);

        var aOut = Path.Combine(_tempRoot, "a1.wav");
        var okAzure = await new AzureSpeechF0TtsAdapter(client, static () => "test-az-key", static () => "koreacentral")
            .SynthesizeToFileAsync(new TtsSynthesisRequest("테스트", "azure-speech-f0", "ko-KR-SunHiNeural", 1.0), aOut, CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.Success, okAzure.Status);
        Assert.Contains(seenRequests, static r => r.AzureKey == "test-az-key" && r.Url.Contains("koreacentral.tts.speech.microsoft.com", StringComparison.Ordinal));

        var mOut = Path.Combine(_tempRoot, "m1.wav");
        var okGemini = await new GeminiFlashTtsAdapter(client, static () => "test-gem-key")
            .SynthesizeToFileAsync(new TtsSynthesisRequest("테스트", "gemini-flash-tts", "Kore", 1.05, BatchDiscountEnabled: true), mOut, CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.Success, okGemini.Status);
        Assert.True(File.Exists(mOut));
    }

    [Fact]
    public async Task SupertonicOnnxTtsAdapter_CallsPythonWorkerOrFallsBackToValidOfflineWav()
    {
        var runner = new AsyncFakeProcessRunner(async (cmd, ct) =>
        {
            if (cmd.Arguments.Contains("missing.py") || cmd.FileName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
            {
                return new ProcessRunResult(1, string.Empty, "ModuleNotFoundError: supertonic");
            }

            var outIdx = cmd.Arguments.ToList().IndexOf("--out");
            var target = cmd.Arguments[outIdx + 1];
            await using var fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await WavDurationReader.WriteFallbackPcmWavAsync(fs, 1.25, cancellationToken: ct);
            return new ProcessRunResult(0, "OK", string.Empty);
        });

        var workerPath = Path.Combine(_tempRoot, "supertonic_tts.py");
        File.WriteAllText(workerPath, "# stub");

        var adapter = new SupertonicOnnxTtsAdapter(runner, "python", workerPath, allowOfflineFallbackWav: true);
        var out1 = Path.Combine(_tempRoot, "st1.wav");
        var res1 = await adapter.SynthesizeToFileAsync(new TtsSynthesisRequest("로컬 음성", "supertonic3-onnx", "ko-narrator-v3", 1.0), out1, CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.Success, res1.Status);
        Assert.InRange(WavDurationReader.ReadDurationSeconds(out1), 1.2, 1.3);

        var fallbackAdapter = new SupertonicOnnxTtsAdapter(runner, "python", "missing.py", allowOfflineFallbackWav: true);
        var out2 = Path.Combine(_tempRoot, "st2.wav");
        var res2 = await fallbackAdapter.SynthesizeToFileAsync(new TtsSynthesisRequest("오프라인 폴백 테스트 문장입니다.", "supertonic3-onnx", "ko-narrator-v3", 1.0), out2, CancellationToken.None);
        Assert.Equal(TtsSynthesisStatus.Success, res2.Status);
        Assert.True(WavDurationReader.ReadDurationSeconds(out2) >= 1.5);
    }

    private static async Task<byte[]> BuildSampleWavBytesAsync(double durationSec)
    {
        using var ms = new MemoryStream();
        await WavDurationReader.WriteFallbackPcmWavAsync(ms, durationSec);
        return ms.ToArray();
    }

    private static StoryboardDocument CreateSampleStoryboard(string[] narrations)
    {
        var cuts = narrations.Select((text, idx) => new StoryboardCut(
            Index: idx + 1,
            Role: $"cut-{idx + 1}",
            VisualKind: "gsap-code-motion",
            RenderEngine: "hyperframes",
            NarrationText: text,
            StartSec: idx * 5,
            DurationSec: 5,
            AssetKey: null,
            Attribution: null)).ToArray();

        return new StoryboardDocument(
            "theme-video-factory/storyboard/v1",
            "ep-test-1",
            "urban-engineering",
            "테스트 토픽",
            "shorts",
            "9:16",
            1080,
            1920,
            cuts.Length * 5,
            "hyperframes",
            "remotion",
            "supertonic3-onnx",
            "faster-whisper-int8",
            narrations[0],
            cuts);
    }

    private sealed class FakeLocalTtsAdapter(string provider, double durationSec) : ITtsSynthesizerAdapter
    {
        public string Provider { get; } = provider;
        public int CallCount { get; private set; }

        public async Task<TtsSynthesisOutcome> SynthesizeToFileAsync(TtsSynthesisRequest request, string destinationPath, CancellationToken cancellationToken)
        {
            CallCount++;
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            var bytes = await WavDurationReader.WriteFallbackPcmWavAsync(fs, durationSec, cancellationToken: cancellationToken);
            return new TtsSynthesisOutcome(TtsSynthesisStatus.Success, Provider, destinationPath, bytes);
        }
    }

    private sealed class AsyncFakeProcessRunner(Func<ProcessCommand, CancellationToken, Task<ProcessRunResult>> handler) : IExternalProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessCommand command, CancellationToken cancellationToken = default)
            => handler(command, cancellationToken);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }
}
