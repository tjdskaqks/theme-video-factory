using System.Text.Json.Serialization;

namespace ThemeVideoFactory.Core.Ingestion;

public sealed record MetSearchResponse(
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("objectIDs")] int[]? ObjectIds);

public sealed record MetObjectResponse(
    [property: JsonPropertyName("objectID")] int ObjectId,
    [property: JsonPropertyName("isPublicDomain")] bool IsPublicDomain,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("artistDisplayName")] string? ArtistDisplayName,
    [property: JsonPropertyName("primaryImage")] string? PrimaryImage,
    [property: JsonPropertyName("objectURL")] string? ObjectUrl);

public sealed record AicConfigDto(
    [property: JsonPropertyName("iiif_url")] string? IiifUrl);

public sealed record AicArtworkDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("artist_title")] string? ArtistTitle,
    [property: JsonPropertyName("is_public_domain")] bool IsPublicDomain,
    [property: JsonPropertyName("image_id")] string? ImageId);

public sealed record AicSearchResponse(
    [property: JsonPropertyName("config")] AicConfigDto? Config,
    [property: JsonPropertyName("data")] AicArtworkDto[]? Data);

public sealed record EmuseumItemDto(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("nameKr")] string? NameKr,
    [property: JsonPropertyName("museumName")] string? MuseumName,
    [property: JsonPropertyName("koglType")] string? KoglType,
    [property: JsonPropertyName("imgUri")] string? ImgUri,
    [property: JsonPropertyName("detailUrl")] string? DetailUrl);

public sealed record EmuseumListResponse(
    [property: JsonPropertyName("list")] EmuseumItemDto[]? List);

public sealed record WikimediaExtMetadataValueDto(
    [property: JsonPropertyName("value")] string? Value);

public sealed record WikimediaExtMetadataDto(
    [property: JsonPropertyName("LicenseShortName")] WikimediaExtMetadataValueDto? LicenseShortName,
    [property: JsonPropertyName("Artist")] WikimediaExtMetadataValueDto? Artist);

public sealed record WikimediaImageInfoDto(
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("descriptionurl")] string? DescriptionUrl,
    [property: JsonPropertyName("extmetadata")] WikimediaExtMetadataDto? ExtMetadata);

public sealed record WikimediaPageDto(
    [property: JsonPropertyName("pageid")] long PageId,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("imageinfo")] WikimediaImageInfoDto[]? ImageInfo);

public sealed record WikimediaQueryDto(
    [property: JsonPropertyName("pages")] WikimediaPageDto[]? Pages);

public sealed record WikimediaSearchResponse(
    [property: JsonPropertyName("query")] WikimediaQueryDto? Query);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(MetSearchResponse))]
[JsonSerializable(typeof(MetObjectResponse))]
[JsonSerializable(typeof(AicSearchResponse))]
[JsonSerializable(typeof(EmuseumListResponse))]
[JsonSerializable(typeof(WikimediaSearchResponse))]
public sealed partial class ArchiveJsonContext : JsonSerializerContext;
