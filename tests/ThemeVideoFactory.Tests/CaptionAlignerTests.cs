using System.Text.Json;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Captions;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Storyboards;

namespace ThemeVideoFactory.Tests;

public sealed class CaptionAlignerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-caption-tests-{Guid.NewGuid():N}");

    public CaptionAlignerTests()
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
    public async Task CaptionAligner_RecalculatesCutTimingsFromActualAudioDuration_AndWritesValidSrtAndJson()
    {
        var storyboard = new StoryboardDocument(
            "theme-video-factory/storyboard/v1",
            "ep-align-1",
            "urban-engineering",
            "대심도 빗물터널",
            "shorts",
            "9:16",
            1080,
            1920,
            30,
            "hyperframes",
            "remotion",
            "supertonic3-onnx",
            "faster-whisper-int8",
            "첫 번째 컷 오프닝 훅입니다.",
            [
                new(1, "opening-hook", "gsap-code-motion", "hyperframes", "첫 번째 컷 오프닝 훅입니다.", 0, 10, null, null),
                new(2, "core-claim", "archival-still", "hyperframes", "두 번째 컷 핵심 근거입니다.", 10, 10, null, null),
                new(3, "longform-cta", "gsap-code-motion", "hyperframes", "세 번째 컷 본편 안내입니다.", 20, 10, null, null)
            ]);

        var audioManifest = new StoryboardAudioManifest(
            "theme-video-factory/audio-manifest/v1",
            "ep-align-1",
            "urban-engineering",
            "shorts",
            10.5,
            0,
            3,
            [
                new(1, "k1", "supertonic3-onnx", "ko-narrator-v3", Path.Combine(_tempRoot, "c1.wav"), 3.5, false),
                new(2, "k2", "supertonic3-onnx", "ko-narrator-v3", Path.Combine(_tempRoot, "c2.wav"), 4.2, false),
                new(3, "k3", "supertonic3-onnx", "ko-narrator-v3", Path.Combine(_tempRoot, "c3.wav"), 2.8, false)
            ],
            []);

        var aligner = new CaptionAligner(new ProportionalFallbackAligner());
        var outDir = Path.Combine(_tempRoot, "captions");

        var result = await aligner.AlignStoryboardAsync(storyboard, audioManifest, outDir);

        Assert.Equal(3, result.Captions.Cuts.Count);
        Assert.Equal(0.0, result.Captions.Cuts[0].StartSec, 3);
        Assert.Equal(3.5, result.Captions.Cuts[0].EndSec, 3);
        Assert.Equal(3.5, result.Captions.Cuts[1].StartSec, 3);
        Assert.Equal(7.7, result.Captions.Cuts[1].EndSec, 3);
        Assert.Equal(7.7, result.Captions.Cuts[2].StartSec, 3);
        Assert.Equal(10.5, result.Captions.Cuts[2].EndSec, 3);

        Assert.True(File.Exists(result.SrtPath));
        Assert.True(File.Exists(result.CaptionsJsonPath));
        Assert.True(File.Exists(result.AlignedStoryboardJsonPath));

        var srt = await File.ReadAllTextAsync(result.SrtPath);
        Assert.Contains("00:00:00,000 --> 00:00:03,500", srt, StringComparison.Ordinal);
        Assert.Contains("00:00:03,500 --> 00:00:07,700", srt, StringComparison.Ordinal);
        Assert.Contains("00:00:07,700 --> 00:00:10,500", srt, StringComparison.Ordinal);
        Assert.Contains("첫 번째 컷 오프닝 훅입니다.", srt, StringComparison.Ordinal);

        using var jsonDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.CaptionsJsonPath));
        Assert.Equal(3, jsonDoc.RootElement.GetProperty("cuts").GetArrayLength());
        Assert.True(jsonDoc.RootElement.GetProperty("cuts")[0].GetProperty("words").GetArrayLength() >= 3);
    }

    [Fact]
    public async Task FasterWhisperAlignerAdapter_ParsesValidPinOutput_AndFallsBackWhenPyAvPinViolated()
    {
        var workerScript = Path.Combine(_tempRoot, "whisper_align.py");
        File.WriteAllText(workerScript, "# stub");

        var okRunner = new StubProcessRunner(new ProcessRunResult(
            0,
            """{"pyavVersion":"18.1.0","computeType":"int8","words":[{"word":"대심도","start":0.0,"end":0.6},{"word":"터널","start":0.6,"end":1.1}]}""",
            string.Empty));

        var okAdapter = new FasterWhisperAlignerAdapter(okRunner, "python", workerScript, new ProportionalFallbackAligner());
        var okResult = await okAdapter.AlignAsync("cut_01.wav", "대심도 터널", 1.2, CancellationToken.None);

        Assert.Equal("faster-whisper-int8", okResult.AlignerUsed);
        Assert.Null(okResult.Warning);
        Assert.Equal(2, okResult.Words.Count);
        Assert.Equal("대심도", okResult.Words[0].Word);

        var badPinRunner = new StubProcessRunner(new ProcessRunResult(
            0,
            """{"pyavVersion":"12.0.0","computeType":"int8","words":[{"word":"대심도","start":0.0,"end":0.6}]}""",
            string.Empty));

        var fallbackAdapter = new FasterWhisperAlignerAdapter(badPinRunner, "python", workerScript, new ProportionalFallbackAligner());
        var fallbackResult = await fallbackAdapter.AlignAsync("cut_01.wav", "대심도 터널", 1.2, CancellationToken.None);

        Assert.Equal("proportional-fallback", fallbackResult.AlignerUsed);
        Assert.NotNull(fallbackResult.Warning);
        Assert.Contains("18.1.0", fallbackResult.Warning, StringComparison.Ordinal);
    }

    private sealed class StubProcessRunner(ProcessRunResult result) : IExternalProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessCommand command, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }
}
