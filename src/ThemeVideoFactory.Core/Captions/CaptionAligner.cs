using System.Globalization;
using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Storyboards;
using ThemeVideoFactory.Core.Workers;

namespace ThemeVideoFactory.Core.Captions;

public sealed record WordAlignmentOutcome(
    string AlignerUsed,
    IReadOnlyList<WordTimestamp> Words,
    string? Warning = null);

public interface IWordAlignerAdapter
{
    Task<WordAlignmentOutcome> AlignAsync(
        string wavPath,
        string referenceText,
        double audioDurationSec,
        CancellationToken cancellationToken);
}

public sealed class ProportionalFallbackAligner : IWordAlignerAdapter
{
    public Task<WordAlignmentOutcome> AlignAsync(
        string wavPath,
        string referenceText,
        double audioDurationSec,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var duration = Math.Max(0.25, audioDurationSec);
        var tokens = (referenceText ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            return Task.FromResult(new WordAlignmentOutcome("proportional-fallback", []));
        }

        var totalWeight = tokens.Sum(static t => Math.Max(1, t.Length));
        var words = new List<WordTimestamp>(tokens.Length);
        var cursor = 0.0;

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            var slice = i == tokens.Length - 1
                ? Math.Max(0.05, duration - cursor)
                : duration * (Math.Max(1, token.Length) / (double)totalWeight);

            var end = i == tokens.Length - 1 ? duration : Math.Min(duration, cursor + slice);
            words.Add(new WordTimestamp(token, Math.Round(cursor, 3), Math.Round(end, 3)));
            cursor = end;
        }

        return Task.FromResult(new WordAlignmentOutcome("proportional-fallback", words));
    }
}

public sealed class FasterWhisperAlignerAdapter(
    IExternalProcessRunner processRunner,
    string pythonExecutable,
    string workerScriptPath,
    IWordAlignerAdapter? fallbackAligner = null) : IWordAlignerAdapter
{
    private readonly IWordAlignerAdapter _fallback = fallbackAligner ?? new ProportionalFallbackAligner();

    public async Task<WordAlignmentOutcome> AlignAsync(
        string wavPath,
        string referenceText,
        double audioDurationSec,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(workerScriptPath))
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = $"faster-whisper worker not found at '{workerScriptPath}'; used proportional fallback." };
        }

        var cmd = new ProcessCommand(
            FileName: pythonExecutable,
            Arguments: [workerScriptPath, "--audio", wavPath, "--compute-type", LocalMediaToolingPolicy.PinnedWhisperComputeType]);

        var run = await processRunner.RunAsync(cmd, cancellationToken);
        if (run.ExitCode != 0 || string.IsNullOrWhiteSpace(run.Stdout))
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = $"faster-whisper exited with code {run.ExitCode} ({run.Stderr.Trim()}); used proportional fallback." };
        }

        WhisperWorkerOutputDto? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(run.Stdout, CaptionJsonContext.Default.WhisperWorkerOutputDto);
        }
        catch (JsonException ex)
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = $"faster-whisper JSON parse error ({ex.Message}); used proportional fallback." };
        }

        if (parsed is null)
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = "faster-whisper returned empty JSON; used proportional fallback." };
        }

        var pinCheck = LocalMediaToolingPolicy.ValidateWhisperEnvironment(parsed.PyAvVersion ?? string.Empty, parsed.ComputeType ?? string.Empty);
        if (!pinCheck.IsValid)
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = $"Whisper environment pin violation: {string.Join("; ", pinCheck.Errors)} — used proportional fallback." };
        }

        var words = (parsed.Words ?? [])
            .Where(static w => !string.IsNullOrWhiteSpace(w.Word))
            .Select(static w => new WordTimestamp(w.Word.Trim(), Math.Round(w.Start, 3), Math.Round(w.End, 3)))
            .ToArray();

        if (words.Length == 0)
        {
            var fb = await _fallback.AlignAsync(wavPath, referenceText, audioDurationSec, cancellationToken);
            return fb with { Warning = "faster-whisper returned 0 words; used proportional fallback." };
        }

        return new WordAlignmentOutcome("faster-whisper-int8", words);
    }
}

public sealed class CaptionAligner(IWordAlignerAdapter aligner)
{
    public async Task<AlignedStoryboardResult> AlignStoryboardAsync(
        StoryboardDocument storyboard,
        StoryboardAudioManifest audioManifest,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storyboard);
        ArgumentNullException.ThrowIfNull(audioManifest);

        var fullOutDir = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullOutDir);

        var audioByIndex = audioManifest.Cuts.ToDictionary(static c => c.CutIndex);
        var alignedCuts = new List<StoryboardCut>(storyboard.Cuts.Count);
        var captionCuts = new List<AlignedCutCaption>(storyboard.Cuts.Count);
        var warnings = new List<string>();
        var cursorSec = 0.0;

        foreach (var cut in storyboard.Cuts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hasAudio = audioByIndex.TryGetValue(cut.Index, out var audioEntry);
            var durationSec = hasAudio && audioEntry!.DurationSec > 0
                ? audioEntry.DurationSec
                : Math.Max(1.0, cut.DurationSec);

            var alignment = await aligner.AlignAsync(
                audioEntry?.AudioPath ?? string.Empty,
                cut.NarrationText,
                durationSec,
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(alignment.Warning) &&
                !warnings.Any(w => string.Equals(w, alignment.Warning, StringComparison.Ordinal)))
            {
                warnings.Add(alignment.Warning);
            }

            var cutStart = Math.Round(cursorSec, 3);
            var cutEnd = Math.Round(cursorSec + durationSec, 3);
            var shiftedWords = alignment.Words
                .Select(w => new WordTimestamp(
                    w.Word,
                    Math.Round(cutStart + w.StartSec, 3),
                    Math.Round(Math.Min(cutEnd, cutStart + w.EndSec), 3)))
                .ToArray();

            captionCuts.Add(new AlignedCutCaption(
                CutIndex: cut.Index,
                StartSec: cutStart,
                EndSec: cutEnd,
                Text: cut.NarrationText,
                AlignerUsed: alignment.AlignerUsed,
                Words: shiftedWords));

            alignedCuts.Add(cut with
            {
                StartSec = (int)Math.Round(cutStart),
                DurationSec = Math.Max(1, (int)Math.Round(durationSec))
            });

            cursorSec = cutEnd;
        }

        var totalDuration = Math.Round(cursorSec, 3);
        var alignedStoryboard = storyboard with
        {
            TotalDurationSec = Math.Max(1, (int)Math.Round(totalDuration)),
            Cuts = alignedCuts
        };

        var captionsDoc = new AlignedCaptionsDocument(
            SchemaId: "theme-video-factory/captions/v1",
            EpisodeId: storyboard.EpisodeId,
            ThemeId: storyboard.ThemeId,
            Format: storyboard.Format,
            TotalDurationSec: totalDuration,
            Cuts: captionCuts,
            Warnings: warnings);

        var captionsJsonPath = Path.Combine(fullOutDir, "captions.json");
        var srtPath = Path.Combine(fullOutDir, "subtitles.srt");
        var alignedStoryboardPath = Path.Combine(fullOutDir, "aligned-storyboard.json");

        await File.WriteAllTextAsync(
            captionsJsonPath,
            JsonSerializer.Serialize(captionsDoc, CaptionJsonContext.Default.AlignedCaptionsDocument),
            Encoding.UTF8,
            cancellationToken);

        await File.WriteAllTextAsync(
            srtPath,
            FormatSrt(captionCuts),
            Encoding.UTF8,
            cancellationToken);

        await File.WriteAllTextAsync(
            alignedStoryboardPath,
            JsonSerializer.Serialize(alignedStoryboard, StoryboardJsonContext.Default.StoryboardDocument),
            Encoding.UTF8,
            cancellationToken);

        return new AlignedStoryboardResult(
            alignedStoryboard,
            captionsDoc,
            captionsJsonPath,
            srtPath,
            alignedStoryboardPath);
    }

    private static string FormatSrt(IReadOnlyList<AlignedCutCaption> cuts)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < cuts.Count; i++)
        {
            var cut = cuts[i];
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine($"{FormatSrtTimestamp(cut.StartSec)} --> {FormatSrtTimestamp(cut.EndSec)}");
            sb.AppendLine(cut.Text.Trim());
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string FormatSrtTimestamp(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0.0, seconds));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2},{ts.Milliseconds:D3}");
    }
}
