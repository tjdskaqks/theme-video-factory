using System.Globalization;
using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Captions;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Storyboards;

namespace ThemeVideoFactory.Core.Rendering;

public sealed class VideoRenderOrchestrator(IExternalProcessRunner processRunner)
{
    private static readonly string[] EditorialPaletteHex =
    [
        "0x090d16", // Obsidian Ink
        "0x0d1526", // Deep Navy
        "0x0c1a1e", // Slate Teal
        "0x131126", // Deep Indigo
        "0x111827"  // Graphite
    ];

    public async Task<bool> ProbeQsvSupportAsync(CancellationToken cancellationToken = default)
    {
        var cmd = new ProcessCommand(
            FileName: "ffmpeg",
            Arguments:
            [
                "-hide_banner",
                "-loglevel", "error",
                "-f", "lavfi",
                "-i", "color=c=black:s=320x240:d=0.2",
                "-c:v", "h264_qsv",
                "-f", "null",
                "-"
            ]);

        var run = await processRunner.RunAsync(cmd, cancellationToken);
        return run.ExitCode == 0;
    }

    public async Task<RenderFormatResult> RenderFormatAsync(
        RenderFormatRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var storyboardJson = await File.ReadAllTextAsync(request.StoryboardJsonPath, cancellationToken);
        var storyboard = JsonSerializer.Deserialize(storyboardJson, StoryboardJsonContext.Default.StoryboardDocument)
            ?? throw new InvalidDataException($"Could not parse storyboard '{request.StoryboardJsonPath}'.");

        var audioJson = await File.ReadAllTextAsync(request.AudioManifestJsonPath, cancellationToken);
        var audioManifest = JsonSerializer.Deserialize(audioJson, TtsJsonContext.Default.StoryboardAudioManifest)
            ?? throw new InvalidDataException($"Could not parse audio manifest '{request.AudioManifestJsonPath}'.");

        AlignedCaptionsDocument? alignedCaptions = null;
        if (!string.IsNullOrWhiteSpace(request.SrtPath))
        {
            var captionsJsonCandidate = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(request.SrtPath))!, "captions.json");
            if (File.Exists(captionsJsonCandidate))
            {
                var capJson = await File.ReadAllTextAsync(captionsJsonCandidate, cancellationToken);
                alignedCaptions = JsonSerializer.Deserialize(capJson, CaptionJsonContext.Default.AlignedCaptionsDocument);
            }
        }

        var outputMp4Path = Path.GetFullPath(request.OutputMp4Path);
        var outDir = Path.GetDirectoryName(outputMp4Path)!;
        Directory.CreateDirectory(outDir);

        var qsvAvailable = await ProbeQsvSupportAsync(cancellationToken);
        var selectedEncoder = qsvAvailable ? "h264_qsv" : "libx264";
        var durationSec = Math.Max(1.0, audioManifest.TotalDurationSec > 0 ? audioManifest.TotalDurationSec : storyboard.TotalDurationSec);

        var cpuCap = Math.Clamp(request.MaxCpuConcurrencyPercent, 1, 50);
        var workers = Math.Max(1, (int)Math.Floor(Environment.ProcessorCount * (cpuCap / 100.0)));

        var hfCheckCmd = $"npx --no-install hyperframes check \"{request.HyperFramesHtmlPath}\"";
        var hfRenderOut = Path.Combine(outDir, $"hyperframes-{request.Format}-visual.mp4");
        var hfRenderCmd = $"npx --no-install hyperframes render \"{request.HyperFramesHtmlPath}\" --output \"{hfRenderOut}\" --width {storyboard.Width} --height {storyboard.Height} --fps 30";

        string? remotionCmd = null;
        if (!string.IsNullOrWhiteSpace(request.RemotionPropsJsonPath) && File.Exists(request.RemotionPropsJsonPath))
        {
            var remotionJson = await File.ReadAllTextAsync(request.RemotionPropsJsonPath, cancellationToken);
            var remotionDoc = JsonSerializer.Deserialize(remotionJson, StoryboardJsonContext.Default.RemotionChartPropsDocument);
            if (remotionDoc is not null && remotionDoc.Scenes.Count > 0)
            {
                var remotionOut = Path.Combine(outDir, $"remotion-{request.Format}-charts.mp4");
                remotionCmd = $"npx remotion render src/index.ts {remotionDoc.CompositionId} --props=\"{request.RemotionPropsJsonPath}\" --output=\"{remotionOut}\" --concurrency={workers} --browser-args=\"--disable-gpu-sandbox\"";
            }
        }

        var notes = new List<string>
        {
            qsvAvailable
                ? "Intel Quick Sync Video (h264_qsv) hardware encoder verified."
                : "Intel h264_qsv unavailable; falling back to software libx264."
        };

        var planPath = Path.Combine(outDir, $"render-plan-{request.Format}.json");
        var plan = new RenderPlanDocument(
            SchemaId: "theme-video-factory/render-plan/v1",
            Format: request.Format,
            Width: storyboard.Width,
            Height: storyboard.Height,
            DurationSec: Math.Round(durationSec, 3),
            SelectedVideoEncoder: selectedEncoder,
            QsvHardwareAvailable: qsvAvailable,
            HyperFramesCheckCommand: hfCheckCmd,
            HyperFramesRenderCommand: hfRenderCmd,
            RemotionRenderCommand: remotionCmd,
            OutputMp4Path: outputMp4Path,
            Notes: notes);

        await File.WriteAllTextAsync(
            planPath,
            JsonSerializer.Serialize(plan, RenderJsonContext.Default.RenderPlanDocument),
            Encoding.UTF8,
            cancellationToken);

        if (request.DryRun)
        {
            notes.Add("Dry-run mode enabled; skipped MP4 encoding.");
            return new RenderFormatResult(true, selectedEncoder, planPath, null, 0, [], notes);
        }

        // 1. Try HyperFrames CLI if installed locally
        string? visualTrackPath = null;
        var hfCheckRun = await processRunner.RunAsync(
            new ProcessCommand("npx", ["--no-install", "hyperframes", "check", request.HyperFramesHtmlPath]),
            cancellationToken);

        if (hfCheckRun.ExitCode == 0)
        {
            var hfRenderRun = await processRunner.RunAsync(
                new ProcessCommand("npx",
                [
                    "--no-install", "hyperframes", "render", request.HyperFramesHtmlPath,
                    "--output", hfRenderOut,
                    "--width", storyboard.Width.ToString(CultureInfo.InvariantCulture),
                    "--height", storyboard.Height.ToString(CultureInfo.InvariantCulture),
                    "--fps", "30"
                ]),
                cancellationToken);

            if (hfRenderRun.ExitCode == 0 && File.Exists(hfRenderOut))
            {
                visualTrackPath = hfRenderOut;
                notes.Add("Rendered deterministic visual track via HyperFrames CLI.");
            }
        }
        else if (!request.AllowFfmpegFallback)
        {
            return new RenderFormatResult(
                false,
                selectedEncoder,
                planPath,
                null,
                0,
                [$"HyperFrames CLI is not installed and AllowFfmpegFallback=false: {hfCheckRun.Stderr}"],
                notes);
        }
        else
        {
            notes.Add("Using cinematic-editorial FFmpeg visual composer + word-highlighted ASS captions + ambient BGM mix.");
        }

        // 2. Write FFmpeg audio concat list
        var concatListPath = Path.Combine(outDir, $"audio-concat-{request.Format}.txt");
        var concatSb = new StringBuilder();
        foreach (var cut in audioManifest.Cuts.OrderBy(static c => c.CutIndex))
        {
            var escaped = cut.AudioPath.Replace("\\", "/", StringComparison.Ordinal).Replace("'", "'\\''", StringComparison.Ordinal);
            concatSb.AppendLine($"file '{escaped}'");
        }

        await File.WriteAllTextAsync(concatListPath, concatSb.ToString(), new UTF8Encoding(false), cancellationToken);

        // 3. Generate editorial ASS overlay with word-level dynamic highlights
        var assOverlayPath = Path.Combine(outDir, $"overlay-{request.Format}.ass");
        var assContent = VisualOverlayComposer.BuildAssOverlay(storyboard, audioManifest, alignedCaptions);
        await File.WriteAllTextAsync(assOverlayPath, assContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken);

        // 4. Encode MP4 (h264_qsv first, automatic retry with libx264 on failure)
        var hasSrt = !string.IsNullOrWhiteSpace(request.SrtPath) && File.Exists(request.SrtPath);
        var encodeRun = await RunFfmpegComposeAsync(
            useQsv: qsvAvailable,
            visualTrackPath: visualTrackPath,
            storyboard: storyboard,
            audioManifest: audioManifest,
            durationSec: durationSec,
            audioConcatListPath: concatListPath,
            assOverlayPath: assOverlayPath,
            srtPath: hasSrt ? request.SrtPath : null,
            outputMp4Path: outputMp4Path,
            cancellationToken: cancellationToken);

        if (encodeRun.ExitCode != 0 && qsvAvailable)
        {
            notes.Add($"h264_qsv encoding failed ({encodeRun.Stderr.Trim()}); automatically retried with libx264.");
            selectedEncoder = "libx264";
            encodeRun = await RunFfmpegComposeAsync(
                useQsv: false,
                visualTrackPath: visualTrackPath,
                storyboard: storyboard,
                audioManifest: audioManifest,
                durationSec: durationSec,
                audioConcatListPath: concatListPath,
                assOverlayPath: assOverlayPath,
                srtPath: hasSrt ? request.SrtPath : null,
                outputMp4Path: outputMp4Path,
                cancellationToken: cancellationToken);
        }

        if (encodeRun.ExitCode != 0 || !File.Exists(outputMp4Path))
        {
            return new RenderFormatResult(
                false,
                selectedEncoder,
                planPath,
                null,
                0,
                [$"FFmpeg encoding failed (exit={encodeRun.ExitCode}): {encodeRun.Stderr}"],
                notes);
        }

        var outputBytes = new FileInfo(outputMp4Path).Length;
        return new RenderFormatResult(true, selectedEncoder, planPath, outputMp4Path, outputBytes, [], notes);
    }

    private Task<ProcessRunResult> RunFfmpegComposeAsync(
        bool useQsv,
        string? visualTrackPath,
        StoryboardDocument storyboard,
        StoryboardAudioManifest audioManifest,
        double durationSec,
        string audioConcatListPath,
        string assOverlayPath,
        string? srtPath,
        string outputMp4Path,
        CancellationToken cancellationToken)
    {
        var width = storyboard.Width;
        var height = storyboard.Height;
        var isVertical = height > width;
        var isCinematicArt = string.Equals(storyboard.ThemeId, "art-history", StringComparison.OrdinalIgnoreCase);
        var isStoryAnime = string.Equals(storyboard.ThemeId, "story-anime", StringComparison.OrdinalIgnoreCase);
        var accentHex = (isCinematicArt || isStoryAnime) ? "0xf5d36f" : "0x38bdf8";
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };

        var escapedAss = EscapeFfmpegFilterPath(assOverlayPath);
        var safeDuration = Math.Max(1.0, durationSec);
        var fadeOutStart = Math.Max(0.5, safeDuration - 2.0);

        // Royalty-free warm ambient lo-fi synth pad generated directly in FFmpeg (Cmaj7/Am9 harmonics, -24dB under voice)
        var ambientBgmFilter = string.Create(
            CultureInfo.InvariantCulture,
            $"aevalsrc=0.055*sin(2*PI*130.81*t)+0.045*sin(2*PI*196.00*t)+0.035*sin(2*PI*246.94*t)+0.025*sin(2*PI*329.63*t):s=44100:d={safeDuration:F3}," +
            $"lowpass=f=520,volume=0.14,afade=t=in:st=0:d=1.5,afade=t=out:st={fadeOutStart:F2}:d=2.0[bgm];");

        // Top & bottom subtle gradient scrim + sleek 8px progress bar + dynamic word-highlighted ASS layer
        var topScrimH = isVertical ? 380 : 210;
        var bottomScrimY = isVertical ? height - 620 : height - 250;
        var bottomScrimH = height - bottomScrimY;
        var finishOverlayChain = string.Create(
            CultureInfo.InvariantCulture,
            $"drawbox=x=0:y=0:w={width}:h={topScrimH}:color=0x05080f@0.58:t=fill," +
            $"drawbox=x=0:y={bottomScrimY}:w={width}:h={bottomScrimH}:color=0x05080f@0.68:t=fill," +
            $"drawbox=x=0:y={height - 8}:w={width}:h=8:color=0xffffff@0.18:t=fill," +
            $"drawbox=x=0:y={height - 8}:w='min({width},trunc({width}*t/{safeDuration:F3}))':h=8:color={accentHex}@0.95:t=fill," +
            $"ass='{escapedAss}'");

        if (!string.IsNullOrWhiteSpace(visualTrackPath))
        {
            args.Add("-i");
            args.Add(visualTrackPath);
            args.Add("-f");
            args.Add("concat");
            args.Add("-safe");
            args.Add("0");
            args.Add("-i");
            args.Add(audioConcatListPath);

            var srtIdx = -1;
            if (!string.IsNullOrWhiteSpace(srtPath))
            {
                args.Add("-i");
                args.Add(srtPath);
                srtIdx = 2;
            }

            var fc = new StringBuilder();
            fc.Append($"[0:v]{finishOverlayChain}[vout];");
            fc.Append(ambientBgmFilter);
            fc.Append("[1:a]aresample=44100,volume=1.15[vox];[vox][bgm]amix=inputs=2:duration=first:dropout_transition=2:normalize=0[aout]");

            args.Add("-filter_complex");
            args.Add(fc.ToString());
            args.Add("-map");
            args.Add("[vout]");
            args.Add("-map");
            args.Add("[aout]");

            if (srtIdx >= 0)
            {
                args.Add("-map");
                args.Add($"{srtIdx}:s:0");
            }
        }
        else
        {
            var audioByIndex = audioManifest.Cuts.ToDictionary(static c => c.CutIndex);
            var cutCount = Math.Max(1, storyboard.Cuts.Count);

            args.Add("-f");
            args.Add("concat");
            args.Add("-safe");
            args.Add("0");
            args.Add("-i");
            args.Add(audioConcatListPath);

            var nextInputIndex = 1;
            var srtInputIndex = -1;
            if (!string.IsNullOrWhiteSpace(srtPath))
            {
                args.Add("-i");
                args.Add(srtPath);
                srtInputIndex = nextInputIndex++;
            }

            var cutDurations = new double[cutCount];
            var cutImageInputMap = new Dictionary<int, int>();
            for (var i = 0; i < cutCount; i++)
            {
                var cut = storyboard.Cuts[i];
                var cutDur = audioByIndex.TryGetValue(cut.Index, out var entry) && entry.DurationSec > 0
                    ? entry.DurationSec
                    : Math.Max(1.0, cut.DurationSec);
                cutDurations[i] = cutDur;

                if (!VisualOverlayComposer.HasRenderableImage(cut.AssetLocalPath))
                {
                    continue;
                }

                args.Add("-loop");
                args.Add("1");
                args.Add("-t");
                args.Add((cutDur + 0.5).ToString("F3", CultureInfo.InvariantCulture));
                args.Add("-i");
                args.Add(Path.GetFullPath(cut.AssetLocalPath!));
                cutImageInputMap[i] = nextInputIndex++;
            }

            // Artwork showcase geometry (generous editorial framing with ambient blurred artwork backdrop)
            var frameX = isVertical ? 56 : 140;
            var frameY = isVertical ? 390 : 215;
            var frameW = (width - (frameX * 2)) & ~1;
            var frameH = (isVertical ? 900 : 590) & ~1;

            var fc = new StringBuilder();
            for (var i = 0; i < cutCount; i++)
            {
                var cutDur = cutDurations[i];
                var bgHex = EditorialPaletteHex[i % EditorialPaletteHex.Length];

                if (cutImageInputMap.TryGetValue(i, out var imgIdx))
                {
                    if (isStoryAnime)
                    {
                        // 2.5D Motion Picture Book / Short Film Cinema Letterbox + Smooth Horizontal Pan
                        var cinemaW = width;
                        var cinemaH = (isVertical ? 760 : 820) & ~1;
                        var cinemaY = (isVertical ? 470 : 130) & ~1;
                        var panW = ((int)(cinemaW * 1.24)) & ~1;
                        var panH = ((int)(cinemaH * 1.12)) & ~1;
                        var safeCutDur = Math.Max(0.5, cutDur);
                        var panXExpr = (i % 2 == 0)
                            ? string.Create(CultureInfo.InvariantCulture, $"min(iw-ow,trunc((iw-ow)*t/{safeCutDur:F3}))")
                            : string.Create(CultureInfo.InvariantCulture, $"max(0,trunc((iw-ow)*(1-t/{safeCutDur:F3})))");

                        fc.Append(string.Create(
                            CultureInfo.InvariantCulture,
                            $"color=c=0x05070b:s={width}x{height}:r=30:d={cutDur:F3}[letterbox{i}];" +
                            $"[{imgIdx}:v]fps=30,trim=duration={cutDur:F3},setpts=PTS-STARTPTS," +
                            $"scale={panW}:{panH}:force_original_aspect_ratio=increase," +
                            $"crop=w={cinemaW}:h={cinemaH}:x='{panXExpr}':y='(ih-oh)/2',setsar=1," +
                            $"drawbox=x=0:y=0:w={cinemaW}:h=2:color={accentHex}@0.65:t=fill," +
                            $"drawbox=x=0:y={cinemaH - 2}:w={cinemaW}:h=2:color={accentHex}@0.65:t=fill[fg{i}];" +
                            $"[letterbox{i}][fg{i}]overlay=x=0:y={cinemaY}:shortest=1[bg{i}];"));
                    }
                    else
                    {
                        // Cinematic Museum + Editorial Hybrid:
                        // 1) Full-bleed blurred darkened ambient artwork backdrop
                        // 2) Crisp foreground artwork (alternating full composition vs detail zoom crop) with 2px hairline accent border
                        var isDetailCrop = (i % 2 == 1);
                        var scaleMultiplier = isDetailCrop ? 1.38 : 1.06;
                        var preW = ((int)(frameW * scaleMultiplier)) & ~1;
                        var preH = ((int)(frameH * scaleMultiplier)) & ~1;
                        var cropXExpr = "(iw-ow)/2";
                        var cropYExpr = isDetailCrop ? "(ih-oh)*0.28" : "(ih-oh)/2";

                        fc.Append(string.Create(
                            CultureInfo.InvariantCulture,
                            $"[{imgIdx}:v]fps=30,trim=duration={cutDur:F3},setpts=PTS-STARTPTS,split=2[ambsrc{i}][fgsrc{i}];" +
                            $"[ambsrc{i}]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},setsar=1,gblur=sigma=34,eq=brightness=-0.26:saturation=0.85[amb{i}];" +
                            $"[fgsrc{i}]scale={preW}:{preH}:force_original_aspect_ratio=increase,crop={frameW}:{frameH}:{cropXExpr}:{cropYExpr},setsar=1," +
                            $"drawbox=x=0:y=0:w={frameW}:h={frameH}:color={accentHex}@0.60:t=2[fg{i}];" +
                            $"[amb{i}][fg{i}]overlay=x={frameX}:y={frameY}:shortest=1[bg{i}];"));
                    }
                }
                else
                {
                    // Clean modern editorial card for pure code/diagram/text cuts
                    fc.Append(string.Create(
                        CultureInfo.InvariantCulture,
                        $"color=c={bgHex}:s={width}x{height}:r=30:d={cutDur:F3}," +
                        $"drawbox=x={frameX}:y={frameY}:w={frameW}:h={frameH}:color=0x162033@0.82:t=fill," +
                        $"drawbox=x={frameX}:y={frameY}:w={frameW}:h={frameH}:color={accentHex}@0.35:t=2," +
                        $"drawbox=x={frameX}:y={frameY}:w=8:h={frameH}:color={accentHex}@0.95:t=fill[bg{i}];"));
                }
            }

            for (var i = 0; i < cutCount; i++)
            {
                fc.Append($"[bg{i}]");
            }

            fc.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"concat=n={cutCount}:v=1:a=0[base];[base]{finishOverlayChain}[vout];"));

            // Mix voice narration with warm royalty-free ambient pad BGM
            fc.Append(ambientBgmFilter);
            fc.Append("[0:a]aresample=44100,volume=1.15[vox];[vox][bgm]amix=inputs=2:duration=first:dropout_transition=2:normalize=0[aout]");

            args.Add("-filter_complex");
            args.Add(fc.ToString());
            args.Add("-map");
            args.Add("[vout]");
            args.Add("-map");
            args.Add("[aout]");

            if (srtInputIndex >= 0)
            {
                args.Add("-map");
                args.Add($"{srtInputIndex}:s:0");
            }
        }

        if (useQsv)
        {
            args.Add("-c:v");
            args.Add("h264_qsv");
            args.Add("-global_quality");
            args.Add("21");
            args.Add("-pix_fmt");
            args.Add("nv12");
        }
        else
        {
            args.Add("-c:v");
            args.Add("libx264");
            args.Add("-preset");
            args.Add("medium");
            args.Add("-crf");
            args.Add("20");
            args.Add("-pix_fmt");
            args.Add("yuv420p");
        }

        args.Add("-c:a");
        args.Add("aac");
        args.Add("-b:a");
        args.Add("192k");

        if (!string.IsNullOrWhiteSpace(srtPath))
        {
            args.Add("-c:s");
            args.Add("mov_text");
            args.Add("-metadata:s:s:0");
            args.Add("language=kor");
        }

        args.Add("-shortest");
        args.Add("-movflags");
        args.Add("+faststart");
        args.Add(outputMp4Path);

        return processRunner.RunAsync(new ProcessCommand("ffmpeg", args), cancellationToken);
    }

    private static string EscapeFfmpegFilterPath(string path) =>
        Path.GetFullPath(path)
            .Replace("\\", "/", StringComparison.Ordinal)
            .Replace(":", "\\:", StringComparison.Ordinal)
            .Replace("'", "\\'", StringComparison.Ordinal);
}
