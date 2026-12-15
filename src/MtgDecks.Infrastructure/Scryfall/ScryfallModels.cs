using System.Text.Json.Serialization;

namespace MtgDecks.Infrastructure.Scryfall;

// Só os campos que o projeto usa (skill scryfall). Documentação: https://scryfall.com/docs/api/cards

internal sealed record ScryfallCard(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("layout")] string? Layout,
    [property: JsonPropertyName("type_line")] string? TypeLine,
    [property: JsonPropertyName("mana_cost")] string? ManaCost,
    [property: JsonPropertyName("cmc")] decimal Cmc,
    [property: JsonPropertyName("colors")] string[]? Colors,
    [property: JsonPropertyName("color_identity")] string[]? ColorIdentity,
    [property: JsonPropertyName("legalities")] Dictionary<string, string>? Legalities,
    [property: JsonPropertyName("oracle_text")] string? OracleText,
    [property: JsonPropertyName("image_uris")] ScryfallImageUris? ImageUris,
    [property: JsonPropertyName("card_faces")] ScryfallCardFace[]? CardFaces);

internal sealed record ScryfallCardFace(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("type_line")] string? TypeLine,
    [property: JsonPropertyName("mana_cost")] string? ManaCost,
    [property: JsonPropertyName("colors")] string[]? Colors,
    [property: JsonPropertyName("oracle_text")] string? OracleText,
    [property: JsonPropertyName("image_uris")] ScryfallImageUris? ImageUris);

internal sealed record ScryfallImageUris([property: JsonPropertyName("normal")] string? Normal);

internal sealed record ScryfallList<T>([property: JsonPropertyName("data")] T[]? Data);

internal sealed record ScryfallCollectionRequest([property: JsonPropertyName("identifiers")] object[] Identifiers);

internal sealed record ScryfallCollectionResponse(
    [property: JsonPropertyName("data")] ScryfallCard[]? Data,
    [property: JsonPropertyName("not_found")] ScryfallIdentifier[]? NotFound);

internal sealed record ScryfallIdentifier(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("id")] Guid? Id);
