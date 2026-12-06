using System.Threading.Channels;
using ThemeVideoFactory.Core.Licensing;
using ThemeVideoFactory.Core.Storage;
using ThemeVideoFactory.Core.Themes;

namespace ThemeVideoFactory.Core.Ingestion;

public sealed class AssetIngestor
{
    private sealed record ApprovedWorkItem(
        string AssetKey,
        IArchiveSourceAdapter Adapter,
        AssetCandidate Candidate,
        LicenseVerdict Verdict);

    private readonly Dictionary<string, IArchiveSourceAdapter> _adapters;
    private readonly FactoryStore _store;

    public AssetIngestor(
        IEnumerable<IArchiveSourceAdapter> adapters,
        FactoryStore store)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(store);

        _adapters = adapters.ToDictionary(static a => a.Provider, StringComparer.OrdinalIgnoreCase);
        _store = store;
    }

    public async Task<IngestReport> IngestAsync(
        ThemeManifest theme,
        string? queryOverride,
        string mediaOutputDirectory,
        int maxItemsPerSource = 10,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var fullMediaDir = Path.GetFullPath(mediaOutputDirectory);
        Directory.CreateDirectory(fullMediaDir);

        var channel = Channel.CreateBounded<ApprovedWorkItem>(new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = true
        });

        var storedAssets = new List<StoredAsset>();
        var warnings = new List<string>();
        var skippedDuplicates = 0;
        var rejectedByLicense = 0;
        var rateLimitedSources = 0;

        var producerTask = Task.Run(async () =>
        {
            try
            {
                var seenKeysInRun = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var source in theme.Sources)
                {
                    if (!_adapters.TryGetValue(source.Provider, out var adapter))
                    {
                        warnings.Add($"No adapter registered for source provider '{source.Provider}'.");
                        continue;
                    }

                    var effectiveQuery = string.IsNullOrWhiteSpace(queryOverride) ? source.DefaultQuery : queryOverride;
                    ArchiveFetchResult fetchResult;
                    try
                    {
                        fetchResult = await adapter.FetchCandidatesAsync(source, effectiveQuery, maxItemsPerSource, cancellationToken);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        warnings.Add($"Provider '{source.Provider}' request failed or timed out: {ex.Message}");
                        continue;
                    }

                    if (fetchResult.Status == ArchiveFetchStatus.RateLimitedOrRejected)
                    {
                        rateLimitedSources++;
                        warnings.Add(fetchResult.Message ?? $"Provider '{source.Provider}' returned HTTP {fetchResult.HttpStatusCode}.");
                        continue;
                    }

                    if (fetchResult.Status == ArchiveFetchStatus.Failed)
                    {
                        warnings.Add(fetchResult.Message ?? $"Provider '{source.Provider}' fetch failed.");
                        continue;
                    }

                    foreach (var candidate in fetchResult.Candidates)
                    {
                        var verdict = LicenseGate.Evaluate(candidate);
                        if (!verdict.IsAllowed)
                        {
                            rejectedByLicense++;
                            warnings.Add($"Rejected '{candidate.Provider}:{candidate.ExternalId}' ({verdict.RejectReason}): {verdict.Detail}");
                            continue;
                        }

                        var assetKey = $"{theme.Id}:{candidate.Provider}:{candidate.ExternalId}";
                        if (!seenKeysInRun.Add(assetKey) || await _store.AssetExistsAsync(assetKey, cancellationToken))
                        {
                            skippedDuplicates++;
                            continue;
                        }

                        await channel.Writer.WriteAsync(new ApprovedWorkItem(assetKey, adapter, candidate, verdict), cancellationToken);
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                warnings.Add($"Producer error: {ex.Message}");
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, cancellationToken);

        var consumerTask = Task.Run(async () =>
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                var safeFileName = SanitizeFileName($"{item.Candidate.Provider}_{item.Candidate.ExternalId}{item.Candidate.MediaExtension}");
                var themeMediaDir = Path.Combine(fullMediaDir, SanitizeFileName(theme.Id));
                Directory.CreateDirectory(themeMediaDir);

                var finalPath = Path.Combine(themeMediaDir, safeFileName);
                var tempPath = finalPath + ".part";

                try
                {
                    long bytesWritten;
                    await using (var fileStream = new FileStream(
                        tempPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        bufferSize: 16_384,
                        useAsync: true))
                    {
                        bytesWritten = await item.Adapter.StreamAssetToAsync(item.Candidate, fileStream, cancellationToken);
                        await fileStream.FlushAsync(cancellationToken);
                    }

                    File.Move(tempPath, finalPath, overwrite: true);

                    var stored = new StoredAsset(
                        AssetKey: item.AssetKey,
                        ThemeId: theme.Id,
                        Provider: item.Candidate.Provider,
                        ExternalId: item.Candidate.ExternalId,
                        Title: item.Candidate.Title,
                        CreatorOrInstitution: item.Candidate.CreatorOrInstitution,
                        NormalizedLicense: item.Verdict.NormalizedLicense,
                        Attribution: item.Verdict.RequiredAttribution,
                        SourceUrl: item.Candidate.SourceUrl,
                        LocalPath: finalPath,
                        ByteLength: bytesWritten,
                        IngestedAt: DateTimeOffset.UtcNow);

                    await _store.SaveAssetAsync(stored, cancellationToken);
                    storedAssets.Add(stored);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }

                    warnings.Add($"Failed to stream '{item.AssetKey}': {ex.Message}");
                }
            }
        }, cancellationToken);

        await Task.WhenAll(producerTask, consumerTask);

        return new IngestReport(
            StoredCount: storedAssets.Count,
            SkippedDuplicateCount: skippedDuplicates,
            RejectedByLicenseCount: rejectedByLicense,
            RateLimitedOrRejectedSourceCount: rateLimitedSources,
            StoredAssets: storedAssets,
            Warnings: warnings);
    }

    private static string SanitizeFileName(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        Span<char> buffer = input.Length <= 256 ? stackalloc char[input.Length] : new char[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            buffer[i] = Array.IndexOf(invalid, ch) >= 0 || ch is ':' or ' ' ? '_' : ch;
        }

        return new string(buffer);
    }
}
