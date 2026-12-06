using System.Text.Json.Serialization;

namespace ThemeVideoFactory.Core.Episodes;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(EpisodeDraft))]
public sealed partial class EpisodeJsonContext : JsonSerializerContext;
