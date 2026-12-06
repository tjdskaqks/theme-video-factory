using System.Text;
using System.Text.Json;
using ThemeVideoFactory.Core.Audio;
using ThemeVideoFactory.Core.Captions;
using ThemeVideoFactory.Core.Episodes;
using ThemeVideoFactory.Core.Ingestion;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Processes;
using ThemeVideoFactory.Core.Rendering;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Storyboards;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Cli;

public static class CliRunner
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(stdout);
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        return command switch
        {
            "themes" => HandleThemes(args[1..], stdout, stderr),
            "ingest" => await HandleIngestAsync(args[1..], stdout, stderr, cancellationToken),
            "draft" => await HandleDraftAsync(args[1..], stdout, stderr, cancellationToken),
            "approve" => await HandleApproveAsync(args[1..], stdout, stderr, cancellationToken),
            "storyboard" => await HandleStoryboardAsync(args[1..], stdout, stderr, cancellationToken),
            "synthesize" => await HandleSynthesizeAsync(args[1..], stdout, stderr, cancellationToken),
            "align" => await HandleAlignAsync(args[1..], stdout, stderr, cancellationToken),
            "render" => await HandleRenderAsync(args[1..], stdout, stderr, cancellationToken),
            "produce" => await HandleProduceAsync(args[1..], stdout, stderr, cancellationToken),
            _ => UnknownCommand(command, stderr)
        };
    }

    private static int HandleThemes(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: themes <list|validate> ...");
            return 1;
        }

        if (string.Equals(args[0], "list", StringComparison.OrdinalIgnoreCase))
        {
            var root = GetOption(args, "--root") ?? Path.Combine(Directory.GetCurrentDirectory(), "themes");
            var results = ThemeCatalog.DiscoverAll(root);
            foreach (var r in results)
            {
                if (r.IsSuccess && r.Manifest is not null)
                {
                    stdout.WriteLine($"OK   {r.Manifest.Id,-20} {r.Manifest.DisplayName} (primary={r.Manifest.Rendering.PrimaryEngine}, tts={r.Manifest.Audio.TtsProvider})");
                }
                else
                {
                    stdout.WriteLine($"FAIL {r.SourceDirectory}: {string.Join("; ", r.Errors)}");
                }
            }

            return results.All(static r => r.IsSuccess) ? 0 : 1;
        }

        if (string.Equals(args[0], "validate", StringComparison.OrdinalIgnoreCase))
        {
            var themeDir = args.Length > 1 ? args[1] : GetOption(args, "--theme");
            if (string.IsNullOrWhiteSpace(themeDir))
            {
                stderr.WriteLine("Missing theme directory path.");
                return 1;
            }

            var loaded = ThemeCatalog.LoadFromDirectory(themeDir);
            if (!loaded.IsSuccess || loaded.Manifest is null)
            {
                foreach (var err in loaded.Errors)
                {
                    stderr.WriteLine($"ERROR: {err}");
                }

                return 1;
            }

            stdout.WriteLine($"VALID theme={loaded.Manifest.Id} sources={loaded.Manifest.Sources.Count} primary={loaded.Manifest.Rendering.PrimaryEngine} chart={loaded.Manifest.Rendering.ChartSceneEngine}");
            return 0;
        }

        stderr.WriteLine($"Unknown themes subcommand '{args[0]}'.");
        return 1;
    }

    private static async Task<int> HandleIngestAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var themeDir = GetOption(args, "--theme");
        var dbPath = GetOption(args, "--db") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "factory.sqlite");
        var mediaDir = GetOption(args, "--media-dir") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "media");
        var query = GetOption(args, "--query");
        var offlineSeed = HasFlag(args, "--offline-seed");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null)
        {
            return 1;
        }

        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync(ct);

        IReadOnlyList<IArchiveSourceAdapter> adapters;
        HttpClient? sharedHttp = null;

        try
        {
            if (offlineSeed)
            {
                adapters =
                [
                    new OfflineSeedAdapter("met-open-access"),
                    new OfflineSeedAdapter("aic-iiif"),
                    new OfflineSeedAdapter("cleveland-open"),
                    new OfflineSeedAdapter("nga-iiif"),
                    new OfflineSeedAdapter("smithsonian-cc0"),
                    new OfflineSeedAdapter("emuseum-kogl1"),
                    new OfflineSeedAdapter("knowledge-sqlite"),
                    new LocalCuratedMarkdownAdapter(theme.ThemeDirectory)
                ];
            }
            else
            {
                sharedHttp = SharedHttpClientFactory.Create();
                adapters =
                [
                    new MetMuseumArchiveAdapter(sharedHttp),
                    new ArtInstituteChicagoAdapter(sharedHttp),
                    new EmuseumKoglAdapter(sharedHttp),
                    new KnowledgeSqliteArchiveAdapter(),
                    new LocalCuratedMarkdownAdapter(theme.ThemeDirectory)
                ];
            }

            var ingestor = new AssetIngestor(adapters, store);
            var report = await ingestor.IngestAsync(theme, query, mediaDir, maxItemsPerSource: 5, cancellationToken: ct);
            stdout.WriteLine($"INGESTED theme={theme.Id} stored={report.StoredCount} duplicates={report.SkippedDuplicateCount} rejected={report.RejectedByLicenseCount} rateLimited={report.RateLimitedOrRejectedSourceCount}");
            return 0;
        }
        finally
        {
            sharedHttp?.Dispose();
        }
    }

    private static async Task<int> HandleDraftAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var themeDir = GetOption(args, "--theme");
        var topic = GetOption(args, "--topic");
        var dbPath = GetOption(args, "--db") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "factory.sqlite");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null || string.IsNullOrWhiteSpace(topic))
        {
            if (string.IsNullOrWhiteSpace(topic))
            {
                stderr.WriteLine("Missing required option: --topic");
            }

            return 1;
        }

        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync(ct);

        var assets = await store.GetAssetsByThemeAsync(theme.Id, ct);
        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var draft = await pipeline.CreateDraftAsync(theme, topic, assets, ct);

        stdout.WriteLine($"EPISODE_ID={draft.EpisodeId}");
        stdout.WriteLine($"STATUS={draft.Status}");
        stdout.WriteLine($"SUGGESTED_HOOK={draft.SuggestedHook}");
        return 0;
    }

    private static async Task<int> HandleApproveAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var episodeId = GetOption(args, "--episode");
        var themeDir = GetOption(args, "--theme");
        var hook = GetOption(args, "--hook");
        var commentary = GetOption(args, "--commentary");
        var dbPath = GetOption(args, "--db") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "factory.sqlite");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null || string.IsNullOrWhiteSpace(episodeId))
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                stderr.WriteLine("Missing required option: --episode");
            }

            return 1;
        }

        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync(ct);

        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var result = await pipeline.SubmitHumanReviewAsync(
            episodeId,
            theme,
            new HumanReviewSubmission(hook ?? string.Empty, true, commentary ?? string.Empty),
            ct);

        if (!result.IsApproved)
        {
            foreach (var err in result.Errors)
            {
                stderr.WriteLine($"ERROR: {err}");
            }

            return 1;
        }

        stdout.WriteLine($"APPROVED episode={episodeId} status={result.Status}");
        return 0;
    }

    private static async Task<int> HandleStoryboardAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var episodeId = GetOption(args, "--episode");
        var themeDir = GetOption(args, "--theme");
        var outDir = GetOption(args, "--out") ?? Path.Combine(Directory.GetCurrentDirectory(), "output", episodeId ?? "episode");
        var dbPath = GetOption(args, "--db") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "factory.sqlite");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null || string.IsNullOrWhiteSpace(episodeId))
        {
            if (string.IsNullOrWhiteSpace(episodeId))
            {
                stderr.WriteLine("Missing required option: --episode");
            }

            return 1;
        }

        await using var store = new FactoryStore(dbPath);
        await store.InitializeAsync(ct);

        var pipeline = new EpisodePipeline(store, new TemplateNarrativeGenerator());
        var result = await pipeline.BuildStoryboardsAsync(episodeId, theme, outDir, ct);
        if (!result.IsSuccess)
        {
            foreach (var err in result.Errors)
            {
                stderr.WriteLine($"ERROR: {err}");
            }

            return 1;
        }

        stdout.WriteLine($"STORYBOARD_DIR={result.OutputDirectory}");
        stdout.WriteLine($"SHORTS_HTML={result.HyperFramesShortsHtmlPath}");
        stdout.WriteLine($"LONGFORM_HTML={result.HyperFramesLongformHtmlPath}");
        stdout.WriteLine($"REMOTION_PROPS={result.RemotionChartPropsPath}");
        stdout.WriteLine($"BLOG_MD={result.BlogMarkdownPath}");
        return 0;
    }

    private static async Task<int> HandleSynthesizeAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var storyboardPath = GetOption(args, "--storyboard");
        var themeDir = GetOption(args, "--theme");
        var outDir = GetOption(args, "--out");
        var cacheDir = GetOption(args, "--cache-dir") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "tts-cache");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null || string.IsNullOrWhiteSpace(storyboardPath) || !File.Exists(storyboardPath))
        {
            stderr.WriteLine("Missing or invalid --storyboard JSON path.");
            return 1;
        }

        outDir ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storyboardPath))!, "audio");
        var sbJson = await File.ReadAllTextAsync(storyboardPath, ct);
        var storyboard = JsonSerializer.Deserialize(sbJson, StoryboardJsonContext.Default.StoryboardDocument);
        if (storyboard is null)
        {
            stderr.WriteLine("Failed to parse storyboard JSON.");
            return 1;
        }

        var processRunner = new SystemExternalProcessRunner();
        using var http = SharedHttpClientFactory.Create();
        var (pythonExe, workersDir) = ResolvePythonWorkerPaths(theme.ThemeDirectory);

        var orchestrator = new TtsOrchestrator(
        [
            new GoogleCloudTtsAdapter(http, () => ResolveSecretEnv(GoogleCloudTtsAdapter.ApiKeyEnvVar, theme.ThemeDirectory)),
            new AzureSpeechF0TtsAdapter(
                http,
                () => ResolveSecretEnv(AzureSpeechF0TtsAdapter.SpeechKeyEnvVar, theme.ThemeDirectory),
                () => ResolveSecretEnv(AzureSpeechF0TtsAdapter.SpeechRegionEnvVar, theme.ThemeDirectory)),
            new GeminiFlashTtsAdapter(http, () => ResolveSecretEnv(GeminiFlashTtsAdapter.ApiKeyEnvVar, theme.ThemeDirectory)),
            new SupertonicOnnxTtsAdapter(processRunner, pythonExe, Path.Combine(workersDir, "supertonic_tts.py"), allowOfflineFallbackWav: true)
        ]);

        var manifest = await orchestrator.SynthesizeStoryboardAsync(storyboard, theme.Audio, cacheDir, outDir, ct);
        stdout.WriteLine($"AUDIO_MANIFEST={Path.Combine(Path.GetFullPath(outDir), "audio-manifest.json")}");
        stdout.WriteLine($"AUDIO_DURATION_SEC={manifest.TotalDurationSec:F2} synthesized={manifest.SynthesizedCount} cacheHits={manifest.CacheHitCount}");
        return 0;
    }

    private static async Task<int> HandleAlignAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var storyboardPath = GetOption(args, "--storyboard");
        var audioManifestPath = GetOption(args, "--audio-manifest");
        var outDir = GetOption(args, "--out");
        var useWhisper = HasFlag(args, "--use-whisper");

        if (string.IsNullOrWhiteSpace(storyboardPath) || !File.Exists(storyboardPath) ||
            string.IsNullOrWhiteSpace(audioManifestPath) || !File.Exists(audioManifestPath))
        {
            stderr.WriteLine("Missing or invalid --storyboard or --audio-manifest JSON path.");
            return 1;
        }

        outDir ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storyboardPath))!, "captions");
        var storyboard = JsonSerializer.Deserialize(await File.ReadAllTextAsync(storyboardPath, ct), StoryboardJsonContext.Default.StoryboardDocument);
        var audioManifest = JsonSerializer.Deserialize(await File.ReadAllTextAsync(audioManifestPath, ct), TtsJsonContext.Default.StoryboardAudioManifest);
        if (storyboard is null || audioManifest is null)
        {
            stderr.WriteLine("Failed to parse storyboard or audio manifest JSON.");
            return 1;
        }

        var fallback = new ProportionalFallbackAligner();
        IWordAlignerAdapter aligner = fallback;
        if (useWhisper)
        {
            var (pythonExe, workersDir) = ResolvePythonWorkerPaths(Directory.GetCurrentDirectory());
            aligner = new FasterWhisperAlignerAdapter(
                new SystemExternalProcessRunner(),
                pythonExe,
                Path.Combine(workersDir, "whisper_align.py"),
                fallback);
        }

        var result = await new CaptionAligner(aligner).AlignStoryboardAsync(storyboard, audioManifest, outDir, ct);
        stdout.WriteLine($"SRT_PATH={result.SrtPath}");
        stdout.WriteLine($"CAPTIONS_JSON={result.CaptionsJsonPath}");
        stdout.WriteLine($"ALIGNED_STORYBOARD={result.AlignedStoryboardJsonPath}");
        return 0;
    }

    private static async Task<int> HandleRenderAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var bundleDir = GetOption(args, "--bundle");
        var themeDir = GetOption(args, "--theme");
        var formatOpt = (GetOption(args, "--format") ?? "shorts").ToLowerInvariant();
        var dryRun = HasFlag(args, "--dry-run");

        var theme = LoadThemeOrWriteError(themeDir, stderr);
        if (theme is null || string.IsNullOrWhiteSpace(bundleDir) || !Directory.Exists(bundleDir))
        {
            stderr.WriteLine("Missing or invalid --bundle directory.");
            return 1;
        }

        var fullBundle = Path.GetFullPath(bundleDir);
        var formats = formatOpt == "both" ? new[] { "shorts", "longform" } : [formatOpt];
        var orchestrator = new VideoRenderOrchestrator(new SystemExternalProcessRunner());

        foreach (var fmt in formats)
        {
            var sbPath = Path.Combine(fullBundle, $"{fmt}-storyboard.json");
            var htmlPath = Path.Combine(fullBundle, $"hyperframes-{fmt}", "index.html");
            var audioManifestPath = Path.Combine(fullBundle, $"audio-{fmt}", "audio-manifest.json");
            var srtPath = Path.Combine(fullBundle, $"captions-{fmt}", "subtitles.srt");
            var remotionPropsPath = Path.Combine(fullBundle, "remotion-charts", "props.json");
            var outMp4 = Path.Combine(fullBundle, $"{fmt}.mp4");

            var renderResult = await orchestrator.RenderFormatAsync(
                new RenderFormatRequest(
                    Format: fmt,
                    StoryboardJsonPath: sbPath,
                    HyperFramesHtmlPath: htmlPath,
                    AudioManifestJsonPath: audioManifestPath,
                    SrtPath: srtPath,
                    RemotionPropsJsonPath: File.Exists(remotionPropsPath) ? remotionPropsPath : null,
                    OutputMp4Path: outMp4,
                    MaxCpuConcurrencyPercent: theme.Rendering.MaxCpuConcurrencyPercent,
                    DryRun: dryRun,
                    AllowFfmpegFallback: true),
                ct);

            if (!renderResult.IsSuccess)
            {
                foreach (var err in renderResult.Errors)
                {
                    stderr.WriteLine($"ERROR: {err}");
                }

                return 1;
            }

            stdout.WriteLine($"RENDER_PLAN_{fmt.ToUpperInvariant()}={renderResult.RenderPlanJsonPath}");
            stdout.WriteLine($"ENCODER_{fmt.ToUpperInvariant()}={renderResult.SelectedVideoEncoder}");
            if (!string.IsNullOrWhiteSpace(renderResult.OutputMp4Path))
            {
                stdout.WriteLine($"MP4_{fmt.ToUpperInvariant()}={renderResult.OutputMp4Path} ({renderResult.OutputBytes} bytes)");
            }
        }

        return 0;
    }

    private static async Task<int> HandleProduceAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var themeDir = GetOption(args, "--theme");
        var topic = GetOption(args, "--topic");
        var hook = GetOption(args, "--hook");
        var commentary = GetOption(args, "--commentary");
        var outDir = GetOption(args, "--out") ?? Path.Combine(Directory.GetCurrentDirectory(), "output", "produce");
        var formatOpt = (GetOption(args, "--format") ?? "shorts").ToLowerInvariant();
        var offlineSeed = HasFlag(args, "--offline-seed");
        var dryRun = HasFlag(args, "--dry-run");
        var useWhisper = HasFlag(args, "--use-whisper");

        if (string.IsNullOrWhiteSpace(themeDir) || string.IsNullOrWhiteSpace(topic) ||
            string.IsNullOrWhiteSpace(hook) || string.IsNullOrWhiteSpace(commentary))
        {
            stderr.WriteLine("Usage: produce --theme <dir> --topic <text> --hook <text> --commentary <text> [--out <dir>] [--format shorts|longform|both] [--offline-seed] [--dry-run]");
            return 1;
        }

        var fullOut = Path.GetFullPath(outDir);
        var dbPath = Path.Combine(fullOut, "factory.sqlite");
        var mediaDir = Path.Combine(fullOut, "media");
        var cacheDir = Path.Combine(fullOut, "tts-cache");
        var bundleDir = Path.Combine(fullOut, "bundle");

        var ingestArgs = new List<string> { "--theme", themeDir, "--db", dbPath, "--media-dir", mediaDir };
        if (offlineSeed) ingestArgs.Add("--offline-seed");
        if (await HandleIngestAsync(ingestArgs.ToArray(), stdout, stderr, ct) != 0) return 1;

        using var draftCapture = new StringWriter();
        if (await HandleDraftAsync(["--theme", themeDir, "--topic", topic, "--db", dbPath], draftCapture, stderr, ct) != 0) return 1;
        var draftText = draftCapture.ToString();
        stdout.Write(draftText);

        var episodeId = ExtractLineValue(draftText, "EPISODE_ID=");
        if (string.IsNullOrWhiteSpace(episodeId))
        {
            stderr.WriteLine("Failed to extract EPISODE_ID from draft output.");
            return 1;
        }

        if (await HandleApproveAsync(["--episode", episodeId, "--theme", themeDir, "--hook", hook, "--commentary", commentary, "--db", dbPath], stdout, stderr, ct) != 0) return 1;
        if (await HandleStoryboardAsync(["--episode", episodeId, "--theme", themeDir, "--out", bundleDir, "--db", dbPath], stdout, stderr, ct) != 0) return 1;

        var formats = formatOpt == "both" ? new[] { "shorts", "longform" } : [formatOpt];
        foreach (var fmt in formats)
        {
            var sbPath = Path.Combine(bundleDir, $"{fmt}-storyboard.json");
            var audioDir = Path.Combine(bundleDir, $"audio-{fmt}");
            var captionDir = Path.Combine(bundleDir, $"captions-{fmt}");

            if (await HandleSynthesizeAsync(["--storyboard", sbPath, "--theme", themeDir, "--out", audioDir, "--cache-dir", cacheDir], stdout, stderr, ct) != 0) return 1;

            var alignArgs = new List<string>
            {
                "--storyboard", sbPath,
                "--audio-manifest", Path.Combine(audioDir, "audio-manifest.json"),
                "--out", captionDir
            };
            if (useWhisper) alignArgs.Add("--use-whisper");
            if (await HandleAlignAsync(alignArgs.ToArray(), stdout, stderr, ct) != 0) return 1;
        }

        var renderArgs = new List<string> { "--bundle", bundleDir, "--theme", themeDir, "--format", formatOpt };
        if (dryRun) renderArgs.Add("--dry-run");
        return await HandleRenderAsync(renderArgs.ToArray(), stdout, stderr, ct);
    }

    private static string? ResolveSecretEnv(string name, string startDirectory)
    {
        var value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process);
        if (!string.IsNullOrWhiteSpace(value)) return value.Trim();

        if (OperatingSystem.IsWindows())
        {
            value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();

            value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }

        // Fallback to gitignored .env.local searching upward from themeDir or CWD
        foreach (var seed in new[] { startDirectory, Directory.GetCurrentDirectory() })
        {
            var current = new DirectoryInfo(Path.GetFullPath(seed));
            while (current is not null)
            {
                var envFile = Path.Combine(current.FullName, ".env.local");
                if (File.Exists(envFile))
                {
                    var text = File.ReadAllText(envFile);
                    foreach (var rawLine in text.AsSpan().EnumerateLines())
                    {
                        var trimmed = rawLine.Trim();
                        if (trimmed.IsEmpty || trimmed[0] == '#') continue;
                        var eq = trimmed.IndexOf('=');
                        if (eq <= 0) continue;
                        if (trimmed[..eq].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            var v = trimmed[(eq + 1)..].Trim().Trim('"').Trim('\'');
                            if (!v.IsEmpty) return v.ToString();
                        }
                    }
                }

                current = current.Parent;
            }
        }

        return null;
    }

    private static (string PythonExe, string WorkersDir) ResolvePythonWorkerPaths(string startDirectory)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            var workersCandidate = Path.Combine(current.FullName, "workers");
            if (Directory.Exists(workersCandidate))
            {
                var venvPython = Path.Combine(workersCandidate, ".venv", "Scripts", "python.exe");
                return (File.Exists(venvPython) ? venvPython : "python", workersCandidate);
            }

            current = current.Parent;
        }

        var fallbackWorkers = Path.Combine(Directory.GetCurrentDirectory(), "workers");
        return ("python", fallbackWorkers);
    }

    private static string ExtractLineValue(string output, string prefix)
    {
        foreach (var line in output.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                return line[prefix.Length..].Trim().ToString();
            }
        }

        return string.Empty;
    }

    private static ThemeManifest? LoadThemeOrWriteError(string? themeDir, TextWriter stderr)
    {
        if (string.IsNullOrWhiteSpace(themeDir))
        {
            stderr.WriteLine("Missing required option: --theme <themeDir>");
            return null;
        }

        var loaded = ThemeCatalog.LoadFromDirectory(themeDir);
        if (!loaded.IsSuccess || loaded.Manifest is null)
        {
            foreach (var err in loaded.Errors)
            {
                stderr.WriteLine($"ERROR: {err}");
            }

            return null;
        }

        return loaded.Manifest;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static bool HasFlag(string[] args, string name)
        => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    private static int UnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{command}'. Run with --help for usage.");
        return 1;
    }

    private static void PrintUsage(TextWriter stdout)
    {
        stdout.WriteLine("ThemeVideoFactory CLI (.NET 11 / C# 14)");
        stdout.WriteLine("Commands:");
        stdout.WriteLine("  themes list [--root <themesDir>]");
        stdout.WriteLine("  themes validate <themeDir>");
        stdout.WriteLine("  ingest --theme <themeDir> [--query <q>] [--db <sqlite>] [--media-dir <dir>] [--offline-seed]");
        stdout.WriteLine("  draft --theme <themeDir> --topic <topic> [--db <sqlite>]");
        stdout.WriteLine("  approve --episode <id> --theme <themeDir> --hook <text> --commentary <text> [--db <sqlite>]");
        stdout.WriteLine("  storyboard --episode <id> --theme <themeDir> --out <outputDir> [--db <sqlite>]");
        stdout.WriteLine("  synthesize --storyboard <json> --theme <themeDir> [--out <audioDir>] [--cache-dir <dir>]");
        stdout.WriteLine("  align --storyboard <json> --audio-manifest <json> [--out <captionDir>] [--use-whisper]");
        stdout.WriteLine("  render --bundle <bundleDir> --theme <themeDir> [--format shorts|longform|both] [--dry-run]");
        stdout.WriteLine("  produce --theme <themeDir> --topic <t> --hook <h> --commentary <c> [--out <dir>] [--format shorts|longform|both] [--offline-seed] [--dry-run]");
    }

    private sealed class OfflineSeedAdapter(string provider) : IArchiveSourceAdapter
    {
        public string Provider { get; } = provider;

        public Task<ArchiveFetchResult> FetchCandidatesAsync(
            ArchiveSourceSpec source,
            string query,
            int maxItems,
            CancellationToken cancellationToken)
        {
            var isKogl = string.Equals(Provider, "emuseum-kogl1", StringComparison.OrdinalIgnoreCase);
            var candidate = new AssetCandidate(
                Provider: Provider,
                ExternalId: $"seed-{Provider}-01",
                Title: isKogl ? "청자 상감운학문 매병 (오프라인 시드)" : $"Open Archive Seed ({Provider}: {query})",
                CreatorOrInstitution: isKogl ? "국립중앙박물관" : "Open Public Domain Archive",
                RawLicense: isKogl ? "kogl-type-1" : "CC0",
                IsPublicDomain: !isKogl,
                SourceUrl: $"{source.Endpoint.TrimEnd('/')}/seed-01",
                MediaDownloadUrl: "seed://local",
                MediaExtension: ".txt");

            return Task.FromResult(new ArchiveFetchResult(ArchiveFetchStatus.Success, [candidate]));
        }

        public async Task<long> StreamAssetToAsync(AssetCandidate candidate, Stream destination, CancellationToken cancellationToken)
        {
            var payload = Encoding.UTF8.GetBytes($"Offline seed asset for {candidate.Provider}:{candidate.ExternalId} — {candidate.Title}\n");
            await using var ms = new MemoryStream(payload, writable: false);
            await ms.CopyToAsync(destination, 4096, cancellationToken);
            return payload.Length;
        }
    }
}
