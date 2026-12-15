namespace MtgDecks.Domain.Formats;

/// <summary>A única fonte das regras de cada formato (ADR 0005, skill novo-formato).</summary>
public static class FormatCatalog
{
    private static FormatRules Constructed(DeckFormat format, string name, string key) =>
        new(format, name, MinMainDeck: 60, MaxMainDeck: null, MaxSideboard: 15, MaxCopies: 4, Singleton: false, HasCommander: false, key);

    public static IReadOnlyList<FormatRules> All { get; } =
    [
        Constructed(DeckFormat.Standard, "Standard", "standard"),
        Constructed(DeckFormat.Pioneer, "Pioneer", "pioneer"),
        Constructed(DeckFormat.Modern, "Modern", "modern"),
        Constructed(DeckFormat.Legacy, "Legacy", "legacy"),
        Constructed(DeckFormat.Vintage, "Vintage", "vintage"),
        Constructed(DeckFormat.Pauper, "Pauper", "pauper"),
        new(DeckFormat.Commander, "Commander", MinMainDeck: 100, MaxMainDeck: 100, MaxSideboard: 0, MaxCopies: 1, Singleton: true, HasCommander: true, "commander"),
        new(DeckFormat.Limited, "Limitado (Draft/Sealed)", MinMainDeck: 40, MaxMainDeck: null, MaxSideboard: null, MaxCopies: null, Singleton: false, HasCommander: false, null),
        new(DeckFormat.Casual, "Casual", MinMainDeck: null, MaxMainDeck: null, MaxSideboard: null, MaxCopies: null, Singleton: false, HasCommander: false, null),
    ];

    public static FormatRules Get(DeckFormat format) =>
        All.FirstOrDefault(r => r.Format == format) ?? throw new DomainException($"Formato desconhecido: {format}.");

    public static bool IsKnown(DeckFormat format) => All.Any(r => r.Format == format);
}
