using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ThemeVideoFactory.Core.Workers;

public abstract record PdfPageRouteOutcome
{
    public sealed record PrimaryPyMuPdf4Llm(int PageNumber, string Reason) : PdfPageRouteOutcome;
    public sealed record FallbackGeminiFlash(int PageNumber, string Reason) : PdfPageRouteOutcome;
    public sealed record RejectedUnsupportedMode(string EngineName, string Reason) : PdfPageRouteOutcome;
}

public static class PdfParsingRouter
{
    public static PdfPageRouteOutcome ValidateEngineConfig(string engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName))
        {
            return new PdfPageRouteOutcome.RejectedUnsupportedMode(string.Empty, "PDF parser engine name must not be empty.");
        }

        var normalized = engineName.Trim();
        if (normalized.Contains("marker", StringComparison.OrdinalIgnoreCase) &&
            normalized.Contains("cpu", StringComparison.OrdinalIgnoreCase))
        {
            return new PdfPageRouteOutcome.RejectedUnsupportedMode(
                normalized,
                "Marker CPU standalone mode is prohibited due to severe local CPU latency/memory overhead. Use PyMuPDF4LLM primary + Gemini Flash fallback.");
        }

        if (string.Equals(normalized, "pymupdf4llm", StringComparison.OrdinalIgnoreCase))
        {
            return new PdfPageRouteOutcome.PrimaryPyMuPdf4Llm(0, "Configured primary PyMuPDF4LLM parser.");
        }

        if (string.Equals(normalized, "gemini-flash", StringComparison.OrdinalIgnoreCase))
        {
            return new PdfPageRouteOutcome.FallbackGeminiFlash(0, "Configured Gemini Flash fallback parser for complex/scanned pages.");
        }

        return new PdfPageRouteOutcome.RejectedUnsupportedMode(
            normalized,
            $"Unsupported PDF parser '{normalized}'. Allowed: pymupdf4llm (primary) + gemini-flash (fallback).");
    }

    public static PdfPageRouteOutcome RoutePage(
        int pageNumber,
        bool hasEmbeddedText,
        int extractedCharCount,
        bool hasComplexTableOrScan)
    {
        if (!hasEmbeddedText || extractedCharCount < 50)
        {
            return new PdfPageRouteOutcome.FallbackGeminiFlash(
                pageNumber,
                "Scanned or low-text-density page routed to Gemini Flash vision fallback.");
        }

        if (hasComplexTableOrScan)
        {
            return new PdfPageRouteOutcome.FallbackGeminiFlash(
                pageNumber,
                "Complex table/diagram layout page routed to Gemini Flash vision fallback.");
        }

        return new PdfPageRouteOutcome.PrimaryPyMuPdf4Llm(
            pageNumber,
            "Standard text page handled by fast local PyMuPDF4LLM parser.");
    }
}

public static class TtsCacheKeyBuilder
{
    public static string ComputeSha256(string text, string provider, string voiceName, double speakingRate)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(provider))
        {
            throw new ArgumentException("TTS provider must not be empty.", nameof(provider));
        }

        if (string.IsNullOrWhiteSpace(voiceName))
        {
            throw new ArgumentException("TTS voiceName must not be empty.", nameof(voiceName));
        }

        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{text.Trim()}|{provider.Trim().ToLowerInvariant()}|{voiceName.Trim()}|{speakingRate:F3}");

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(hashBytes);
    }
}

public sealed record WhisperEnvironmentValidation(bool IsValid, IReadOnlyList<string> Errors);

public static class LocalMediaToolingPolicy
{
    public const string PinnedPyAvVersion = "18.1.0";
    public const string PinnedWhisperComputeType = "int8";

    public static IReadOnlyList<string> BuildFfmpegVideoEncodeArgs(bool qsvAvailable, string inputPath, string outputPath)
    {
        if (qsvAvailable)
        {
            return
            [
                "-y",
                "-i", inputPath,
                "-c:v", "h264_qsv",
                "-global_quality", "22",
                "-pix_fmt", "yuv420p",
                "-c:a", "aac",
                "-b:a", "192k",
                outputPath
            ];
        }

        return
        [
            "-y",
            "-i", inputPath,
            "-c:v", "libx264",
            "-preset", "medium",
            "-crf", "20",
            "-pix_fmt", "yuv420p",
            "-c:a", "aac",
            "-b:a", "192k",
            outputPath
        ];
    }

    public static WhisperEnvironmentValidation ValidateWhisperEnvironment(string pyAvVersion, string computeType)
    {
        var errors = new List<string>();
        if (!string.Equals(pyAvVersion?.Trim(), PinnedPyAvVersion, StringComparison.Ordinal))
        {
            errors.Add($"Windows faster-whisper requires pinned av=={PinnedPyAvVersion} (actual: '{pyAvVersion}').");
        }

        if (!string.Equals(computeType?.Trim(), PinnedWhisperComputeType, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"faster-whisper compute_type must be '{PinnedWhisperComputeType}' for local CPU efficiency (actual: '{computeType}').");
        }

        return new WhisperEnvironmentValidation(errors.Count == 0, errors);
    }

    public static IReadOnlyList<string> BuildYtDlpArgs(string targetUrl, string outputTemplate)
    {
        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            throw new ArgumentException("Target URL must not be empty.", nameof(targetUrl));
        }

        return
        [
            "--js-runtimes", "node",
            "--no-playlist",
            "-o", outputTemplate,
            targetUrl
        ];
    }
}
