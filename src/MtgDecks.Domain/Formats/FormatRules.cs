namespace MtgDecks.Domain.Formats;

/// <summary>
/// O que cada formato permite (ADR 0005). Null = sem limite. No Commander, o deck principal conta o comandante.
/// </summary>
/// <param name="MaxSideboard">0 = o formato não tem sideboard.</param>
/// <param name="ScryfallLegalityKey">Chave em <c>legalities</c> da Scryfall; null = não confere legalidade.</param>
public sealed record FormatRules(
    DeckFormat Format,
    string DisplayName,
    int? MinMainDeck,
    int? MaxMainDeck,
    int? MaxSideboard,
    int? MaxCopies,
    bool Singleton,
    bool HasCommander,
    string? ScryfallLegalityKey);
