using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Processes;

namespace ThemeVideoFactory.Core.Audio;

public sealed class SupertonicOnnxTtsAdapter(
    IExternalProcessRunner processRunner,
    string pythonExecutable,
    string workerScriptPath,
    bool allowOfflineFallbackWav = true) : ITtsSynthesizerAdapter
{
    private bool _supertonicWorkerUnavailable;

    public string Provider => "supertonic3-onnx";

    public async Task<TtsSynthesisOutcome> SynthesizeToFileAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        EnsureParentDirectory(destinationPath);

        if (!_supertonicWorkerUnavailable && File.Exists(workerScriptPath))
        {
            var cmd = new ProcessCommand(
                FileName: pythonExecutable,
                Arguments:
                [
                    workerScriptPath,
                    "--text", request.Text,
                    "--voice", request.VoiceName,
                    "--rate", request.SpeakingRate.ToString("F2", CultureInfo.InvariantCulture),
                    "--out", destinationPath
                ]);

            var run = await processRunner.RunAsync(cmd, cancellationToken);
            if (run.ExitCode == 0 && File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 44)
            {
                return new TtsSynthesisOutcome(
                    TtsSynthesisStatus.Success,
                    Provider,
                    destinationPath,
                    new FileInfo(destinationPath).Length,
                    "Synthesized locally via Supertonic ONNX worker.");
            }

            _supertonicWorkerUnavailable = true;

            if (!allowOfflineFallbackWav)
            {
                return new TtsSynthesisOutcome(
                    TtsSynthesisStatus.Failed,
                    Provider,
                    null,
                    0,
                    $"Supertonic worker failed (exit={run.ExitCode}): {run.Stderr}");
            }
        }
        else if (!allowOfflineFallbackWav)
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.Failed,
                Provider,
                null,
                0,
                $"Supertonic worker script not found at '{workerScriptPath}'.");
        }

        // 2nd fallback on Windows: built-in offline Korean SAPI voice (Microsoft Heami Desktop) so real Korean audio plays even when HF is unreachable.
        if (OperatingSystem.IsWindows() && await TrySynthesizeWindowsKoreanSapiAsync(request, destinationPath, cancellationToken))
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.Success,
                Provider,
                destinationPath,
                new FileInfo(destinationPath).Length,
                "Synthesized offline Korean speech via Windows built-in Korean voice (Supertonic model download was unavailable).");
        }

        // Final fallback (Linux/CI without local TTS): deterministic PCM WAV proportional to speaking rate.
        var estimatedSec = Math.Clamp(request.Text.Length / (5.5 * Math.Max(0.5, request.SpeakingRate)), 1.5, 45.0);
        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        var bytes = await WavDurationReader.WriteFallbackPcmWavAsync(fs, estimatedSec, cancellationToken: cancellationToken);
        await fs.FlushAsync(cancellationToken);

        return new TtsSynthesisOutcome(
            TtsSynthesisStatus.Success,
            Provider,
            destinationPath,
            bytes,
            "Generated offline fallback PCM WAV (run workers/setup-workers.ps1 to enable neural Supertonic ONNX voice).");
    }

    private async Task<bool> TrySynthesizeWindowsKoreanSapiAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var tempTextPath = destinationPath + ".txt";
        try
        {
            await File.WriteAllTextAsync(tempTextPath, request.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken);
            var sapiRate = Math.Clamp((int)Math.Round((request.SpeakingRate - 1.0) * 10.0), -5, 5);
            var script = $$"""
                $ErrorActionPreference = 'Stop'
                Add-Type -AssemblyName System.Speech
                $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
                try {
                    $koVoice = $synth.GetInstalledVoices() | Where-Object { $_.VoiceInfo.Culture.Name -like 'ko*' } | Select-Object -First 1
                    if ($null -ne $koVoice) { $synth.SelectVoice($koVoice.VoiceInfo.Name) }
                    $synth.Rate = {{sapiRate}}
                    $synth.Volume = 100
                    $text = Get-Content -LiteralPath '{{EscapePsSingleQuote(tempTextPath)}}' -Raw -Encoding UTF8
                    $synth.SetOutputToWaveFile('{{EscapePsSingleQuote(destinationPath)}}')
                    $synth.Speak($text)
                    $synth.SetOutputToNull()
                } finally {
                    $synth.Dispose()
                }
                """;

            var run = await processRunner.RunAsync(
                new ProcessCommand("powershell", ["-NoProfile", "-NonInteractive", "-Command", script]),
                cancellationToken);

            return run.ExitCode == 0 && File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 1024;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
        finally
        {
            if (File.Exists(tempTextPath))
            {
                File.Delete(tempTextPath);
            }
        }
    }

    private static string EscapePsSingleQuote(string path) => path.Replace("'", "''", StringComparison.Ordinal);

    private static void EnsureParentDirectory(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}

public sealed class GoogleCloudTtsAdapter(HttpClient httpClient, Func<string?> apiKeyProvider) : ITtsSynthesizerAdapter
{
    public const string ApiKeyEnvVar = "GOOGLE_CLOUD_TTS_API_KEY";
    public string Provider => "google-cloud-tts";

    public async Task<TtsSynthesisOutcome> SynthesizeToFileAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var apiKey = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.MissingCredentials,
                Provider,
                null,
                0,
                $"Set environment variable '{ApiKeyEnvVar}' to enable Google Cloud Chirp 3 HD TTS (1M chars/month free). See docs/TTS-SETUP.md.");
        }

        var langCode = ExtractLanguageCode(request.VoiceName);
        var payload = new GoogleTtsSynthesizeRequest(
            Input: new GoogleTtsInputDto(request.Text),
            Voice: new GoogleTtsVoiceDto(langCode, request.VoiceName),
            AudioConfig: new GoogleTtsAudioConfigDto("LINEAR16", request.SpeakingRate));

        var json = JsonSerializer.Serialize(payload, TtsJsonContext.Default.GoogleTtsSynthesizeRequest);
        var url = $"https://texttospeech.googleapis.com/v1/text:synthesize?key={Uri.EscapeDataString(apiKey.Trim())}";
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync(url, content, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.Failed,
                Provider,
                null,
                0,
                $"Google Cloud TTS returned HTTP {(int)response.StatusCode}.");
        }

        await using var respStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var parsed = await JsonSerializer.DeserializeAsync(respStream, TtsJsonContext.Default.GoogleTtsSynthesizeResponse, cancellationToken);
        if (string.IsNullOrWhiteSpace(parsed?.AudioContent))
        {
            return new TtsSynthesisOutcome(TtsSynthesisStatus.Failed, Provider, null, 0, "Google Cloud TTS returned empty audioContent.");
        }

        var written = await WriteBase64ToFileAsync(parsed.AudioContent, destinationPath, cancellationToken);
        return new TtsSynthesisOutcome(TtsSynthesisStatus.Success, Provider, destinationPath, written, "Synthesized via Google Cloud TTS.");
    }

    private static string ExtractLanguageCode(string voiceName)
    {
        var firstDash = voiceName.IndexOf('-');
        if (firstDash > 0)
        {
            var secondDash = voiceName.IndexOf('-', firstDash + 1);
            if (secondDash > firstDash)
            {
                return voiceName[..secondDash];
            }
        }

        return "ko-KR";
    }

    internal static async Task<long> WriteBase64ToFileAsync(string base64, string destinationPath, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var bytes = Convert.FromBase64String(base64);
        await using var ms = new MemoryStream(bytes, writable: false);
        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 16_384, useAsync: true);
        await ms.CopyToAsync(fs, 16_384, cancellationToken);
        await fs.FlushAsync(cancellationToken);
        return bytes.Length;
    }
}

public sealed class AzureSpeechF0TtsAdapter(
    HttpClient httpClient,
    Func<string?> speechKeyProvider,
    Func<string?> regionProvider) : ITtsSynthesizerAdapter
{
    public const string SpeechKeyEnvVar = "AZURE_SPEECH_KEY";
    public const string SpeechRegionEnvVar = "AZURE_SPEECH_REGION";
    public string Provider => "azure-speech-f0";

    public async Task<TtsSynthesisOutcome> SynthesizeToFileAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var key = speechKeyProvider();
        var region = regionProvider();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(region))
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.MissingCredentials,
                Provider,
                null,
                0,
                $"Set environment variables '{SpeechKeyEnvVar}' and '{SpeechRegionEnvVar}' (e.g. koreacentral) to enable Azure Speech F0 (500K chars/month free). See docs/TTS-SETUP.md.");
        }

        var ratePercent = (int)Math.Round((request.SpeakingRate - 1.0) * 100.0);
        var rateAttr = ratePercent >= 0 ? $"+{ratePercent}%" : $"{ratePercent}%";
        var escapedText = SecurityElement.Escape(request.Text) ?? request.Text;
        var voice = string.IsNullOrWhiteSpace(request.VoiceName) ? "ko-KR-SunHiNeural" : request.VoiceName;
        var ssml = $"""
            <speak version='1.0' xml:lang='ko-KR'>
              <voice name='{voice}'>
                <prosody rate='{rateAttr}'>{escapedText}</prosody>
              </voice>
            </speak>
            """;

        var url = $"https://{region.Trim()}.tts.speech.microsoft.com/cognitiveservices/v1";
        using var msg = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml")
        };
        msg.Headers.Add("Ocp-Apim-Subscription-Key", key.Trim());
        msg.Headers.Add("X-Microsoft-OutputFormat", "riff-24khz-16bit-mono-pcm");
        msg.Headers.TryAddWithoutValidation("User-Agent", "ThemeVideoFactory/1.0");

        using var response = await httpClient.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.Failed,
                Provider,
                null,
                0,
                $"Azure Speech F0 returned HTTP {(int)response.StatusCode}.");
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 16_384, useAsync: true);
        await sourceStream.CopyToAsync(fileStream, 16_384, cancellationToken);
        await fileStream.FlushAsync(cancellationToken);

        return new TtsSynthesisOutcome(TtsSynthesisStatus.Success, Provider, destinationPath, fileStream.Length, "Synthesized via Azure Speech F0.");
    }
}

public sealed class GeminiFlashTtsAdapter(HttpClient httpClient, Func<string?> apiKeyProvider) : ITtsSynthesizerAdapter
{
    public const string ApiKeyEnvVar = "GEMINI_API_KEY";
    public string Provider => "gemini-flash-tts";

    public async Task<TtsSynthesisOutcome> SynthesizeToFileAsync(
        TtsSynthesisRequest request,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var apiKey = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.MissingCredentials,
                Provider,
                null,
                0,
                $"Set environment variable '{ApiKeyEnvVar}' to enable Gemini Flash TTS (Batch 50% discount supported). See docs/TTS-SETUP.md.");
        }

        var payload = new GeminiTtsRequest(
            Contents: [new GeminiContentDto([new GeminiTextPartDto(request.Text)])],
            GenerationConfig: new GeminiGenerationConfigDto(
                ResponseModalities: ["AUDIO"],
                SpeechConfig: new GeminiSpeechConfigDto(
                    new GeminiVoiceConfigWrapperDto(
                        new GeminiSpeechVoiceConfigDto(request.VoiceName)))));

        var json = JsonSerializer.Serialize(payload, TtsJsonContext.Default.GeminiTtsRequest);
        var modeSegment = request.BatchDiscountEnabled ? "batchGenerateContent" : "generateContent";
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash-preview-tts:{modeSegment}?key={Uri.EscapeDataString(apiKey.Trim())}";

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync(url, content, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return new TtsSynthesisOutcome(
                TtsSynthesisStatus.Failed,
                Provider,
                null,
                0,
                $"Gemini Flash TTS ({modeSegment}) returned HTTP {(int)response.StatusCode}.");
        }

        await using var respStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var parsed = await JsonSerializer.DeserializeAsync(respStream, TtsJsonContext.Default.GeminiTtsResponse, cancellationToken);
        var base64 = parsed?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault()?.InlineData?.Data;
        if (string.IsNullOrWhiteSpace(base64))
        {
            return new TtsSynthesisOutcome(TtsSynthesisStatus.Failed, Provider, null, 0, "Gemini Flash TTS returned empty audio payload.");
        }

        var written = await GoogleCloudTtsAdapter.WriteBase64ToFileAsync(base64, destinationPath, cancellationToken);
        return new TtsSynthesisOutcome(
            TtsSynthesisStatus.Success,
            Provider,
            destinationPath,
            written,
            request.BatchDiscountEnabled ? "Synthesized via Gemini Flash TTS (Batch 50% mode)." : "Synthesized via Gemini Flash TTS.");
    }
}
