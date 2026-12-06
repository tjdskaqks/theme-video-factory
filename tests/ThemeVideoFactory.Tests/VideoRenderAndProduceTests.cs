using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Cli;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Rendering;
using ThemeVideoFactory.Core.Storyboards;

namespace ThemeVideoFactory.Tests;

public sealed class VideoRenderAndProduceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"tvf-render-tests-{Guid.NewGuid():N}");

    public VideoRenderAndProduceTests()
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

    [Theory]
    [InlineData(true, "h264_qsv")]
    [InlineData(false, "libx264")]
    public async Task VideoRenderOrchestrator_SelectsH264QsvWhenProbeSucceeds_AndFallsBackToLibx264(
        bool qsvAvailable,
        string expectedEncoder)
    {
        var bundle = await CreateRenderFixtureBundleAsync();
        var observedCommands = new List<ProcessCommand>();

        var runner = new StubProcessRunner(cmd =>
        {
            observedCommands.Add(cmd);

            // QSV probe call
            if (cmd.FileName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase) &&
                cmd.Arguments.Contains("-f") && cmd.Arguments.Contains("null"))
            {
                return new ProcessRunResult(qsvAvailable ? 0 : 1, string.Empty, qsvAvailable ? string.Empty : "qsv unavailable");
            }

            // HyperFrames CLI unavailable -> forces FFmpeg render fallback
            if (cmd.FileName.Equals("npx", StringComparison.OrdinalIgnoreCase))
            {
                return new ProcessRunResult(1, string.Empty, "hyperframes not installed");
            }

            // Final FFmpeg MP4 creation
            if (cmd.FileName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase))
            {
                var outPath = cmd.Arguments[^1];
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                File.WriteAllBytes(outPath, new byte[4096]);
                return new ProcessRunResult(0, "OK", string.Empty);
            }

            return new ProcessRunResult(0, string.Empty, string.Empty);
        });

        var orchestrator = new VideoRenderOrchestrator(runner);
        var result = await orchestrator.RenderFormatAsync(new RenderFormatRequest(
            Format: "shorts",
            StoryboardJsonPath: bundle.StoryboardJson,
            HyperFramesHtmlPath: bundle.HyperFramesHtml,
            AudioManifestJsonPath: bundle.AudioManifestJson,
            SrtPath: bundle.SrtPath,
            RemotionPropsJsonPath: bundle.RemotionPropsJson,
            OutputMp4Path: Path.Combine(_tempRoot, $"out-{expectedEncoder}.mp4"),
            MaxCpuConcurrencyPercent: 50,
            DryRun: false,
            AllowFfmpegFallback: true));

        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        Assert.Equal(expectedEncoder, result.SelectedVideoEncoder);
        Assert.True(File.Exists(result.RenderPlanJsonPath));
        Assert.True(File.Exists(result.OutputMp4Path!));

        var finalFfmpeg = observedCommands.Last(static c => c.FileName.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(expectedEncoder, finalFfmpeg.Arguments);
        Assert.Contains(finalFfmpeg.Arguments, static a => a.Contains("overlay=", StringComparison.Ordinal));

        using var planDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.RenderPlanJsonPath));
        var remotionCmd = planDoc.RootElement.GetProperty("remotionRenderCommand").GetString()!;
        Assert.Contains("--output", remotionCmd, StringComparison.Ordinal);
        Assert.Contains("--concurrency", remotionCmd, StringComparison.Ordinal);
        Assert.DoesNotContain("--quality", remotionCmd, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliRunner_ProduceCommand_RunsFullEndToEndPipelineInDryRunModeWithoutApiKeys()
    {
        var themeDir = FindThemeDirectory("urban-engineering");
        var outDir = Path.Combine(_tempRoot, "produce-e2e");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliRunner.RunAsync(
        [
            "produce",
            "--theme", themeDir,
            "--topic", "대심도 빗물저류터널 설계 원리",
            "--hook", "집중호우가 쏟아질 때 도시 지하 40m에서는 어떤 수리 계산이 작동할까요?",
            "--commentary", "단순 침수 보도가 아니라 지하 40m 대심도 터널의 와류 유입구 설계, 저류 용량 한계, 그리고 하천 방류 타이밍 제어의 토목 공학적 트레이드오프를 원천 자료와 수치로 분석합니다.",
            "--out", outDir,
            "--offline-seed",
            "--format", "shorts",
            "--dry-run"
        ], stdout, stderr, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(outDir, "bundle", "shorts-storyboard.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "bundle", "audio-shorts", "audio-manifest.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "bundle", "captions-shorts", "subtitles.srt")));
        Assert.True(File.Exists(Path.Combine(outDir, "bundle", "captions-shorts", "captions.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "bundle", "render-plan-shorts.json")));
    }

    private async Task<(string StoryboardJson, string HyperFramesHtml, string AudioManifestJson, string SrtPath, string RemotionPropsJson)> CreateRenderFixtureBundleAsync()
    {
        var dir = Path.Combine(_tempRoot, $"fixture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);

        var wavPath = Path.Combine(dir, "cut_01.wav");
        await using (var fs = new FileStream(wavPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await WavDurationReader.WriteFallbackPcmWavAsync(fs, 2.0);
        }

        var sampleImgPath = Path.Combine(dir, "artwork.jpg");
        await File.WriteAllBytesAsync(sampleImgPath, [0xFF, 0xD8, 0xFF, 0xD9]);

        var storyboard = new StoryboardDocument(
            "theme-video-factory/storyboard/v1",
            "ep-r1",
            "urban-engineering",
            "테스트",
            "shorts",
            "9:16",
            1080,
            1920,
            2,
            "hyperframes",
            "remotion",
            "supertonic3-onnx",
            "faster-whisper-int8",
            "오프닝 훅",
            [new(1, "opening-hook", "gsap-code-motion", "hyperframes", "오프닝 훅", 0, 2, "asset-1", "Sample CC0", sampleImgPath)]);

        var sbPath = Path.Combine(dir, "shorts-storyboard.json");
        await File.WriteAllTextAsync(sbPath, JsonSerializer.Serialize(storyboard, StoryboardJsonContext.Default.StoryboardDocument), Encoding.UTF8);

        var htmlPath = Path.Combine(dir, "index.html");
        await File.WriteAllTextAsync(htmlPath, "<!DOCTYPE html><html><body>OK</body></html>", Encoding.UTF8);

        var audioManifest = new StoryboardAudioManifest(
            "theme-video-factory/audio-manifest/v1",
            "ep-r1",
            "urban-engineering",
            "shorts",
            2.0,
            0,
            1,
            [new(1, "hash1", "supertonic3-onnx", "ko-narrator-v3", wavPath, 2.0, false)],
            []);
        var audioPath = Path.Combine(dir, "audio-manifest.json");
        await File.WriteAllTextAsync(audioPath, JsonSerializer.Serialize(audioManifest, TtsJsonContext.Default.StoryboardAudioManifest), Encoding.UTF8);

        var srtPath = Path.Combine(dir, "subtitles.srt");
        await File.WriteAllTextAsync(srtPath, "1\n00:00:00,000 --> 00:00:02,000\n오프닝 훅\n\n", Encoding.UTF8);

        var remotionProps = new RemotionChartPropsDocument(
            "remotion-chart-props/v1",
            "ep-r1",
            "urban-engineering",
            "urban-engineering-charts",
            30,
            1920,
            1080,
            50,
            4,
            "npx remotion render src/index.ts urban-engineering-charts --props=./remotion-charts/props.json --output=./remotion-charts/charts.mp4 --concurrency=4",
            [new(1, "key-metric", "remotion-chart", 0, 2, "Cut 01", "차트")]);
        var remotionPath = Path.Combine(dir, "props.json");
        await File.WriteAllTextAsync(remotionPath, JsonSerializer.Serialize(remotionProps, StoryboardJsonContext.Default.RemotionChartPropsDocument), Encoding.UTF8);

        return (sbPath, htmlPath, audioPath, srtPath, remotionPath);
    }

    private static string FindThemeDirectory(string themeId)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "themes", themeId);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException($"Theme '{themeId}' not found.");
    }

    private sealed class StubProcessRunner(Func<ProcessCommand, ProcessRunResult> handler) : IExternalProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessCommand command, CancellationToken cancellationToken = default)
            => Task.FromResult(handler(command));
    }
}
