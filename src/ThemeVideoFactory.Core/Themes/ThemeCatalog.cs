using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;

namespace ThemeVideoFactory.Core.Themes;

public static class ThemeCatalog
{
    private static readonly FrozenSet<string> AllowedTtsProviders = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "google-cloud-tts",
        "azure-speech-f0",
        "gemini-flash-tts",
        "supertonic3-onnx");

    private static readonly FrozenSet<string> AllowedPrimaryEngines = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "hyperframes");

    private static readonly FrozenSet<string> AllowedChartEngines = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "remotion",
        "hyperframes");

    private static readonly SearchValues<char> WhitespaceSearch = SearchValues.Create(" \t\r\n");

    public static IReadOnlyList<ThemeLoadResult> DiscoverAll(string themesRootDirectory)
    {
        if (string.IsNullOrWhiteSpace(themesRootDirectory) || !Directory.Exists(themesRootDirectory))
        {
            return [];
        }

        var results = new List<ThemeLoadResult>();
        foreach (var dir in Directory.GetDirectories(themesRootDirectory).OrderBy(static d => d, StringComparer.OrdinalIgnoreCase))
        {
            var manifestPath = Path.Combine(dir, "theme.yaml");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            results.Add(LoadFromDirectory(dir));
        }

        return results;
    }

    public static ThemeLoadResult LoadFromDirectory(string themeDirectory)
    {
        var fullThemeDir = Path.GetFullPath(themeDirectory);
        var manifestPath = Path.Combine(fullThemeDir, "theme.yaml");
        if (!File.Exists(manifestPath))
        {
            return new ThemeLoadResult(false, null, [$"theme.yaml not found in '{fullThemeDir}'."], fullThemeDir);
        }

        var errors = new List<string>();
        var yamlText = File.ReadAllText(manifestPath);
        var parsed = ParseYaml(yamlText, errors);

        ValidateParsedManifest(parsed, fullThemeDir, errors);

        if (errors.Count > 0)
        {
            return new ThemeLoadResult(false, null, errors, fullThemeDir);
        }

        var manifest = new ThemeManifest(
            SchemaVersion: parsed.SchemaVersion,
            Id: parsed.Id,
            DisplayName: parsed.DisplayName,
            Language: parsed.Language,
            ThemeDirectory: fullThemeDir,
            Persona: new PersonaSpec(parsed.NarratorRole, parsed.Tone, parsed.EditorialAngle),
            Sources: parsed.Sources.Select(static s => new ArchiveSourceSpec(
                s.Provider,
                s.Endpoint,
                s.DefaultQuery,
                s.RequiredLicense,
                string.IsNullOrWhiteSpace(s.ObjectEndpoint) ? null : s.ObjectEndpoint)).ToArray(),
            HumanReview: new HumanReviewSpec(
                parsed.RequireHookApproval,
                parsed.RequireEditorialCommentary,
                parsed.MinCommentaryChars),
            Outputs: new OutputsSpec(
                Shorts: new VideoFormatSpec(
                    parsed.ShortsEnabled,
                    parsed.ShortsTargetDurationSec,
                    parsed.ShortsAspectRatio,
                    parsed.ShortsTargetCuts),
                Longform: new VideoFormatSpec(
                    parsed.LongformEnabled,
                    parsed.LongformTargetDurationSec,
                    parsed.LongformAspectRatio,
                    parsed.LongformTargetCuts),
                BlogMarkdownEnabled: parsed.BlogMarkdownEnabled),
            Rendering: new RenderingSpec(
                parsed.PrimaryEngine,
                parsed.ChartSceneEngine,
                parsed.TemplatesDir,
                parsed.PromptsDir,
                parsed.MaxCpuConcurrencyPercent,
                parsed.ForbiddenCssProperties.ToArray()),
            Audio: new AudioSpec(
                parsed.TtsProvider,
                parsed.VoiceName,
                parsed.SpeakingRate,
                parsed.WordAligner,
                parsed.BatchDiscountEnabled,
                string.IsNullOrWhiteSpace(parsed.FallbackTtsProvider) ? null : parsed.FallbackTtsProvider,
                string.IsNullOrWhiteSpace(parsed.FallbackVoiceName) ? null : parsed.FallbackVoiceName));

        return new ThemeLoadResult(true, manifest, [], fullThemeDir);
    }

    private static void ValidateParsedManifest(MutableManifest parsed, string fullThemeDir, List<string> errors)
    {
        if (parsed.SchemaVersion != 1)
        {
            errors.Add($"Unsupported schemaVersion '{parsed.SchemaVersion}'. Expected 1.");
        }

        if (string.IsNullOrWhiteSpace(parsed.Id))
        {
            errors.Add("Missing required field: id.");
        }

        if (string.IsNullOrWhiteSpace(parsed.DisplayName))
        {
            errors.Add("Missing required field: displayName.");
        }

        if (string.IsNullOrWhiteSpace(parsed.NarratorRole) ||
            string.IsNullOrWhiteSpace(parsed.Tone) ||
            string.IsNullOrWhiteSpace(parsed.EditorialAngle))
        {
            errors.Add("Incomplete persona section (narratorRole, tone, editorialAngle are required).");
        }

        if (parsed.Sources.Count == 0)
        {
            errors.Add("At least one archive source must be declared under sources.");
        }
        else
        {
            foreach (var source in parsed.Sources)
            {
                if (string.Equals(source.Provider, "met-open-access", StringComparison.OrdinalIgnoreCase) &&
                    !source.Endpoint.Contains("/v1.1", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("DeprecatedMetEndpoint: The Met /v1/search is permanently retired (HTTP 410 Gone). Use /public/collection/v1.1/search and objectEndpoint /public/collection/v1/objects.");
                }
            }
        }

        if (!parsed.RequireHookApproval || !parsed.RequireEditorialCommentary || parsed.MinCommentaryChars < 40)
        {
            errors.Add("humanReview guardrails must enable requireHookApproval=true, requireEditorialCommentary=true, and minCommentaryChars >= 40 to pass monetization policies.");
        }

        if (parsed.AudioTtsMissing || string.IsNullOrWhiteSpace(parsed.TtsProvider))
        {
            errors.Add("Missing required field: audio.ttsProvider.");
        }
        else if (string.Equals(parsed.TtsProvider, "edge-tts", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("ForbiddenTtsProvider: 'edge-tts' is strictly prohibited due to Microsoft ToS violation.");
        }
        else if (!AllowedTtsProviders.Contains(parsed.TtsProvider))
        {
            errors.Add($"Unsupported audio.ttsProvider '{parsed.TtsProvider}'. Allowed: google-cloud-tts, azure-speech-f0, gemini-flash-tts, supertonic3-onnx.");
        }

        if (!string.IsNullOrWhiteSpace(parsed.FallbackTtsProvider))
        {
            if (string.Equals(parsed.FallbackTtsProvider, "edge-tts", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("ForbiddenTtsProvider: 'edge-tts' is strictly prohibited as fallbackTtsProvider.");
            }
            else if (!AllowedTtsProviders.Contains(parsed.FallbackTtsProvider))
            {
                errors.Add($"Unsupported audio.fallbackTtsProvider '{parsed.FallbackTtsProvider}'.");
            }
        }

        if (!AllowedPrimaryEngines.Contains(parsed.PrimaryEngine))
        {
            errors.Add($"Unsupported rendering.primaryEngine '{parsed.PrimaryEngine}'. Expected 'hyperframes'.");
        }

        if (!AllowedChartEngines.Contains(parsed.ChartSceneEngine))
        {
            errors.Add($"Unsupported rendering.chartSceneEngine '{parsed.ChartSceneEngine}'. Allowed: remotion, hyperframes.");
        }

        if (parsed.MaxCpuConcurrencyPercent is < 1 or > 50)
        {
            errors.Add($"rendering.maxCpuConcurrencyPercent must be between 1 and 50 (actual: {parsed.MaxCpuConcurrencyPercent}).");
        }

        var templatesPath = ResolveSafeSubpath(fullThemeDir, parsed.TemplatesDir, "rendering.templatesDir", errors);
        var promptsPath = ResolveSafeSubpath(fullThemeDir, parsed.PromptsDir, "rendering.promptsDir", errors);

        if (promptsPath is not null && !Directory.Exists(promptsPath))
        {
            errors.Add($"Prompts directory does not exist: '{promptsPath}'.");
        }

        if (templatesPath is not null)
        {
            if (!Directory.Exists(templatesPath))
            {
                errors.Add($"Templates directory does not exist: '{templatesPath}'.");
            }
            else
            {
                ValidateTemplatesCss(templatesPath, parsed.ForbiddenCssProperties, errors);
            }
        }
    }

    private static string? ResolveSafeSubpath(string rootDir, string relativePath, string fieldName, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            errors.Add($"Missing required field: {fieldName}.");
            return null;
        }

        var combined = Path.GetFullPath(Path.Combine(rootDir, relativePath));
        var normalizedRoot = rootDir.EndsWith(Path.DirectorySeparatorChar)
            ? rootDir
            : rootDir + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(combined, rootDir, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Path traversal detected in {fieldName}: '{relativePath}'.");
            return null;
        }

        return combined;
    }

    private static void ValidateTemplatesCss(string templatesPath, List<string> declaredForbidden, List<string> errors)
    {
        var forbiddenTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "backdrop-filter",
            "filter:blur"
        };

        foreach (var token in declaredForbidden)
        {
            var compact = StripWhitespace(token);
            if (!string.IsNullOrEmpty(compact))
            {
                forbiddenTokens.Add(compact);
            }
        }

        foreach (var file in Directory.EnumerateFiles(templatesPath, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".html", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".css", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var content = File.ReadAllText(file);
            var lineNo = 0;
            foreach (var rawLine in content.AsSpan().EnumerateLines())
            {
                lineNo++;
                var compactLine = StripWhitespace(rawLine);
                if (compactLine.Length == 0)
                {
                    continue;
                }

                foreach (var forbidden in forbiddenTokens)
                {
                    if (compactLine.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"Forbidden CSS property '{forbidden}' detected in template '{Path.GetFileName(file)}' at line {lineNo}.");
                    }
                }
            }
        }
    }

    private static string StripWhitespace(ReadOnlySpan<char> input)
    {
        if (input.IndexOfAny(WhitespaceSearch) < 0)
        {
            return input.ToString();
        }

        Span<char> buffer = input.Length <= 512 ? stackalloc char[input.Length] : new char[input.Length];
        var written = 0;
        foreach (var ch in input)
        {
            if (!WhitespaceSearch.Contains(ch))
            {
                buffer[written++] = ch;
            }
        }

        return new string(buffer[..written]);
    }

    private static MutableManifest ParseYaml(string yamlText, List<string> errors)
    {
        var manifest = new MutableManifest();
        var section = string.Empty;
        var subSection = string.Empty;
        MutableSource? currentSource = null;
        var lineNo = 0;

        foreach (var rawLine in yamlText.AsSpan().EnumerateLines())
        {
            lineNo++;
            var stripped = StripYamlComment(rawLine);
            if (stripped.IsWhiteSpace())
            {
                continue;
            }

            var indent = CountLeadingSpaces(stripped);
            var trimmed = stripped[indent..].TrimEnd();

            if (indent == 0)
            {
                subSection = string.Empty;
                currentSource = null;

                if (!TrySplitKeyValue(trimmed, out var key, out var value))
                {
                    errors.Add($"Line {lineNo}: invalid YAML entry.");
                    continue;
                }

                if (value.IsEmpty)
                {
                    section = key.ToString();
                }
                else
                {
                    section = string.Empty;
                    ApplyRootField(manifest, key, Unquote(value), lineNo, errors);
                }

                continue;
            }

            if (section.Equals("sources", StringComparison.Ordinal))
            {
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    currentSource = new MutableSource();
                    manifest.Sources.Add(currentSource);
                    var itemContent = trimmed[2..].TrimStart();
                    if (TrySplitKeyValue(itemContent, out var k, out var v))
                    {
                        ApplySourceField(currentSource, k, Unquote(v), lineNo, errors);
                    }
                }
                else if (currentSource is not null && TrySplitKeyValue(trimmed, out var k, out var v))
                {
                    ApplySourceField(currentSource, k, Unquote(v), lineNo, errors);
                }
                else
                {
                    errors.Add($"Line {lineNo}: invalid source entry.");
                }

                continue;
            }

            if (section.Equals("rendering", StringComparison.Ordinal) &&
                subSection.Equals("forbiddenCssProperties", StringComparison.Ordinal) &&
                trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                manifest.ForbiddenCssProperties.Add(Unquote(trimmed[2..].Trim()));
                continue;
            }

            if (indent == 2)
            {
                if (!TrySplitKeyValue(trimmed, out var key, out var value))
                {
                    errors.Add($"Line {lineNo}: invalid YAML mapping under '{section}'.");
                    continue;
                }

                if (value.IsEmpty)
                {
                    subSection = key.ToString();
                }
                else
                {
                    subSection = string.Empty;
                    ApplySectionField(manifest, section, key, Unquote(value), lineNo, errors);
                }

                continue;
            }

            if (indent >= 4)
            {
                if (!TrySplitKeyValue(trimmed, out var key, out var value))
                {
                    errors.Add($"Line {lineNo}: invalid nested YAML mapping under '{section}.{subSection}'.");
                    continue;
                }

                ApplyNestedOutputField(manifest, section, subSection, key, Unquote(value), lineNo, errors);
            }
        }

        return manifest;
    }

    private static void ApplyRootField(MutableManifest m, ReadOnlySpan<char> key, string value, int lineNo, List<string> errors)
    {
        if (key.Equals("schemaVersion", StringComparison.Ordinal))
        {
            if (int.TryParse(value, CultureInfo.InvariantCulture, out var version))
            {
                m.SchemaVersion = version;
            }
            else
            {
                errors.Add($"Line {lineNo}: schemaVersion must be an integer.");
            }
        }
        else if (key.Equals("id", StringComparison.Ordinal))
        {
            m.Id = value;
        }
        else if (key.Equals("displayName", StringComparison.Ordinal))
        {
            m.DisplayName = value;
        }
        else if (key.Equals("language", StringComparison.Ordinal))
        {
            m.Language = value;
        }
        else
        {
            errors.Add($"Line {lineNo}: unknown root key '{key}'.");
        }
    }

    private static void ApplySourceField(MutableSource source, ReadOnlySpan<char> key, string value, int lineNo, List<string> errors)
    {
        if (key.Equals("provider", StringComparison.Ordinal))
        {
            source.Provider = value;
        }
        else if (key.Equals("endpoint", StringComparison.Ordinal))
        {
            source.Endpoint = value;
        }
        else if (key.Equals("objectEndpoint", StringComparison.Ordinal))
        {
            source.ObjectEndpoint = value;
        }
        else if (key.Equals("defaultQuery", StringComparison.Ordinal))
        {
            source.DefaultQuery = value;
        }
        else if (key.Equals("requiredLicense", StringComparison.Ordinal))
        {
            source.RequiredLicense = value;
        }
        else
        {
            errors.Add($"Line {lineNo}: unknown source key '{key}'.");
        }
    }

    private static void ApplySectionField(MutableManifest m, string section, ReadOnlySpan<char> key, string value, int lineNo, List<string> errors)
    {
        switch (section)
        {
            case "persona":
                if (key.Equals("narratorRole", StringComparison.Ordinal)) m.NarratorRole = value;
                else if (key.Equals("tone", StringComparison.Ordinal)) m.Tone = value;
                else if (key.Equals("editorialAngle", StringComparison.Ordinal)) m.EditorialAngle = value;
                else errors.Add($"Line {lineNo}: unknown persona key '{key}'.");
                break;

            case "humanReview":
                if (key.Equals("requireHookApproval", StringComparison.Ordinal) && bool.TryParse(value, out var hook))
                {
                    m.RequireHookApproval = hook;
                }
                else if (key.Equals("requireEditorialCommentary", StringComparison.Ordinal) && bool.TryParse(value, out var comm))
                {
                    m.RequireEditorialCommentary = comm;
                }
                else if (key.Equals("minCommentaryChars", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var minChars))
                {
                    m.MinCommentaryChars = minChars;
                }
                else
                {
                    errors.Add($"Line {lineNo}: invalid humanReview key or value '{key}: {value}'.");
                }

                break;

            case "rendering":
                if (key.Equals("primaryEngine", StringComparison.Ordinal)) m.PrimaryEngine = value;
                else if (key.Equals("chartSceneEngine", StringComparison.Ordinal)) m.ChartSceneEngine = value;
                else if (key.Equals("templatesDir", StringComparison.Ordinal)) m.TemplatesDir = value;
                else if (key.Equals("promptsDir", StringComparison.Ordinal)) m.PromptsDir = value;
                else if (key.Equals("maxCpuConcurrencyPercent", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var cpu))
                {
                    m.MaxCpuConcurrencyPercent = cpu;
                }
                else
                {
                    errors.Add($"Line {lineNo}: invalid rendering key or value '{key}: {value}'.");
                }

                break;

            case "audio":
                if (key.Equals("ttsProvider", StringComparison.Ordinal))
                {
                    m.TtsProvider = value;
                    m.AudioTtsMissing = false;
                }
                else if (key.Equals("voiceName", StringComparison.Ordinal)) m.VoiceName = value;
                else if (key.Equals("speakingRate", StringComparison.Ordinal) && double.TryParse(value, CultureInfo.InvariantCulture, out var rate))
                {
                    m.SpeakingRate = rate;
                }
                else if (key.Equals("wordAligner", StringComparison.Ordinal)) m.WordAligner = value;
                else if (key.Equals("batchDiscountEnabled", StringComparison.Ordinal) && bool.TryParse(value, out var batch)) m.BatchDiscountEnabled = batch;
                else if (key.Equals("fallbackTtsProvider", StringComparison.Ordinal)) m.FallbackTtsProvider = value;
                else if (key.Equals("fallbackVoiceName", StringComparison.Ordinal)) m.FallbackVoiceName = value;
                else
                {
                    errors.Add($"Line {lineNo}: invalid audio key or value '{key}: {value}'.");
                }

                break;

            default:
                errors.Add($"Line {lineNo}: unknown section '{section}'.");
                break;
        }
    }

    private static void ApplyNestedOutputField(MutableManifest m, string section, string subSection, ReadOnlySpan<char> key, string value, int lineNo, List<string> errors)
    {
        if (!section.Equals("outputs", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNo}: unexpected nested key '{key}' in '{section}.{subSection}'.");
            return;
        }

        switch (subSection)
        {
            case "shorts":
                if (key.Equals("enabled", StringComparison.Ordinal) && bool.TryParse(value, out var se)) m.ShortsEnabled = se;
                else if (key.Equals("targetDurationSec", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var sd)) m.ShortsTargetDurationSec = sd;
                else if (key.Equals("aspectRatio", StringComparison.Ordinal)) m.ShortsAspectRatio = value;
                else if (key.Equals("targetCuts", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var sc)) m.ShortsTargetCuts = sc;
                else errors.Add($"Line {lineNo}: invalid outputs.shorts key '{key}'.");
                break;

            case "longform":
                if (key.Equals("enabled", StringComparison.Ordinal) && bool.TryParse(value, out var le)) m.LongformEnabled = le;
                else if (key.Equals("targetDurationSec", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var ld)) m.LongformTargetDurationSec = ld;
                else if (key.Equals("aspectRatio", StringComparison.Ordinal)) m.LongformAspectRatio = value;
                else if (key.Equals("targetCuts", StringComparison.Ordinal) && int.TryParse(value, CultureInfo.InvariantCulture, out var lc)) m.LongformTargetCuts = lc;
                else errors.Add($"Line {lineNo}: invalid outputs.longform key '{key}'.");
                break;

            case "blogMarkdown":
                if (key.Equals("enabled", StringComparison.Ordinal) && bool.TryParse(value, out var be)) m.BlogMarkdownEnabled = be;
                else errors.Add($"Line {lineNo}: invalid outputs.blogMarkdown key '{key}'.");
                break;

            default:
                errors.Add($"Line {lineNo}: unknown outputs subsection '{subSection}'.");
                break;
        }
    }

    private static ReadOnlySpan<char> StripYamlComment(ReadOnlySpan<char> line)
    {
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (ch == '#' && !inSingle && !inDouble)
            {
                return line[..i];
            }
        }

        return line;
    }

    private static int CountLeadingSpaces(ReadOnlySpan<char> line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static bool TrySplitKeyValue(ReadOnlySpan<char> line, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value)
    {
        var colonIndex = line.IndexOf(':');
        if (colonIndex <= 0)
        {
            key = default;
            value = default;
            return false;
        }

        key = line[..colonIndex].Trim();
        value = colonIndex + 1 < line.Length ? line[(colonIndex + 1)..].Trim() : ReadOnlySpan<char>.Empty;
        return true;
    }

    private static string Unquote(ReadOnlySpan<char> value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].ToString();
        }

        return value.ToString();
    }

    private sealed class MutableManifest
    {
        public int SchemaVersion { get; set; }
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Language { get; set; } = "ko-KR";
        public string NarratorRole { get; set; } = string.Empty;
        public string Tone { get; set; } = string.Empty;
        public string EditorialAngle { get; set; } = string.Empty;
        public List<MutableSource> Sources { get; } = [];
        public bool RequireHookApproval { get; set; }
        public bool RequireEditorialCommentary { get; set; }
        public int MinCommentaryChars { get; set; }
        public bool ShortsEnabled { get; set; }
        public int ShortsTargetDurationSec { get; set; }
        public string ShortsAspectRatio { get; set; } = "9:16";
        public int ShortsTargetCuts { get; set; }
        public bool LongformEnabled { get; set; }
        public int LongformTargetDurationSec { get; set; }
        public string LongformAspectRatio { get; set; } = "16:9";
        public int LongformTargetCuts { get; set; }
        public bool BlogMarkdownEnabled { get; set; }
        public string PrimaryEngine { get; set; } = string.Empty;
        public string ChartSceneEngine { get; set; } = string.Empty;
        public string TemplatesDir { get; set; } = string.Empty;
        public string PromptsDir { get; set; } = string.Empty;
        public int MaxCpuConcurrencyPercent { get; set; }
        public List<string> ForbiddenCssProperties { get; } = [];
        public bool AudioTtsMissing { get; set; } = true;
        public string TtsProvider { get; set; } = string.Empty;
        public string VoiceName { get; set; } = string.Empty;
        public double SpeakingRate { get; set; } = 1.0;
        public string WordAligner { get; set; } = string.Empty;
        public bool BatchDiscountEnabled { get; set; }
        public string FallbackTtsProvider { get; set; } = string.Empty;
        public string FallbackVoiceName { get; set; } = string.Empty;
    }

    private sealed class MutableSource
    {
        public string Provider { get; set; } = string.Empty;
        public string Endpoint { get; set; } = string.Empty;
        public string ObjectEndpoint { get; set; } = string.Empty;
        public string DefaultQuery { get; set; } = string.Empty;
        public string RequiredLicense { get; set; } = string.Empty;
    }
}
