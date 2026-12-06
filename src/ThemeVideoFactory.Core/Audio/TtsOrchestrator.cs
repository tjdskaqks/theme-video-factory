using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Storyboards;
using ThemeVideoFactory.Core.Themes;
using ThemeVideoFactory.Core.Workers;

namespace ThemeVideoFactory.Core.Audio;

public sealed class TtsOrchestrator
{
    private readonly Dictionary<string, ITtsSynthesizerAdapter> _adapters;

    public TtsOrchestrator(IEnumerable<ITtsSynthesizerAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToDictionary(static a => a.Provider, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<StoryboardAudioManifest> SynthesizeStoryboardAsync(
        StoryboardDocument storyboard,
        AudioSpec audioSpec,
        string cacheDirectory,
        string outputAudioDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storyboard);
        ArgumentNullException.ThrowIfNull(audioSpec);

        var fullCacheDir = Path.GetFullPath(cacheDirectory);
        var fullOutDir = Path.GetFullPath(outputAudioDirectory);
        Directory.CreateDirectory(fullCacheDir);
        Directory.CreateDirectory(fullOutDir);

        var providerChain = BuildProviderChain(audioSpec);
        var cutEntries = new List<CutAudioEntry>(storyboard.Cuts.Count);
        var notes = new List<string>();
        var cacheHits = 0;
        var synthesized = 0;
        var totalDuration = 0.0;

        foreach (var cut in storyboard.Cuts)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var cutOutPath = Path.Combine(fullOutDir, $"cut_{cut.Index:D2}.wav");
            CutAudioEntry? resolvedEntry = null;

            foreach (var (providerName, voiceName, batchMode) in providerChain)
            {
                if (!_adapters.TryGetValue(providerName, out var adapter))
                {
                    continue;
                }

                var cacheKey = TtsCacheKeyBuilder.ComputeSha256(cut.NarrationText, providerName, voiceName, audioSpec.SpeakingRate);
                var cachePath = Path.Combine(fullCacheDir, $"{cacheKey}.wav");

                if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 44)
                {
                    await CopyFileStreamAsync(cachePath, cutOutPath, cancellationToken);
                    var cachedDur = WavDurationReader.ReadDurationSeconds(cutOutPath);
                    resolvedEntry = new CutAudioEntry(cut.Index, cacheKey, providerName, voiceName, cutOutPath, cachedDur, FromCache: true);
                    cacheHits++;
                    break;
                }

                var tempPath = Path.ChangeExtension(cachePath, ".tmp.wav");
                var req = new TtsSynthesisRequest(cut.NarrationText, providerName, voiceName, audioSpec.SpeakingRate, batchMode);
                var outcome = await adapter.SynthesizeToFileAsync(req, tempPath, cancellationToken);

                if (outcome.Status == TtsSynthesisStatus.Success && File.Exists(tempPath))
                {
                    File.Move(tempPath, cachePath, overwrite: true);
                    await CopyFileStreamAsync(cachePath, cutOutPath, cancellationToken);
                    var measuredDur = WavDurationReader.ReadDurationSeconds(cutOutPath);
                    resolvedEntry = new CutAudioEntry(cut.Index, cacheKey, providerName, voiceName, cutOutPath, measuredDur, FromCache: false);
                    synthesized++;
                    if (!string.IsNullOrWhiteSpace(outcome.Message))
                    {
                        AddUniqueNote(notes, outcome.Message);
                    }

                    break;
                }

                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                AddUniqueNote(notes, $"[{providerName}] {outcome.Status}: {outcome.Message}");
            }

            if (resolvedEntry is null)
            {
                throw new InvalidOperationException($"All TTS providers failed for cut {cut.Index}. Notes: {string.Join(" | ", notes)}");
            }

            totalDuration += resolvedEntry.DurationSec;
            cutEntries.Add(resolvedEntry);
        }

        var manifest = new StoryboardAudioManifest(
            SchemaId: "theme-video-factory/audio-manifest/v1",
            EpisodeId: storyboard.EpisodeId,
            ThemeId: storyboard.ThemeId,
            Format: storyboard.Format,
            TotalDurationSec: Math.Round(totalDuration, 3),
            CacheHitCount: cacheHits,
            SynthesizedCount: synthesized,
            Cuts: cutEntries,
            Notes: notes);

        var manifestPath = Path.Combine(fullOutDir, "audio-manifest.json");
        await File.WriteAllTextAsync(
            manifestPath,
            JsonSerializer.Serialize(manifest, TtsJsonContext.Default.StoryboardAudioManifest),
            Encoding.UTF8,
            cancellationToken);

        return manifest;
    }

    private static List<(string Provider, string Voice, bool BatchMode)> BuildProviderChain(AudioSpec spec)
    {
        var chain = new List<(string Provider, string Voice, bool BatchMode)>
        {
            (spec.TtsProvider, spec.VoiceName, spec.BatchDiscountEnabled)
        };

        if (!string.IsNullOrWhiteSpace(spec.FallbackTtsProvider) &&
            !string.Equals(spec.FallbackTtsProvider, spec.TtsProvider, StringComparison.OrdinalIgnoreCase))
        {
            var fbVoice = string.IsNullOrWhiteSpace(spec.FallbackVoiceName) ? spec.VoiceName : spec.FallbackVoiceName;
            chain.Add((spec.FallbackTtsProvider, fbVoice, false));
        }

        if (!chain.Any(static c => string.Equals(c.Provider, "supertonic3-onnx", StringComparison.OrdinalIgnoreCase)))
        {
            chain.Add(("supertonic3-onnx", "F1", false));
        }

        return chain;
    }

    private static async Task CopyFileStreamAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        await using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16_384, useAsync: true);
        await using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 16_384, useAsync: true);
        await src.CopyToAsync(dst, 16_384, cancellationToken);
        await dst.FlushAsync(cancellationToken);
    }

    private static void AddUniqueNote(List<string> notes, string message)
    {
        if (!notes.Any(n => string.Equals(n, message, StringComparison.Ordinal)))
        {
            notes.Add(message);
        }
    }
}
