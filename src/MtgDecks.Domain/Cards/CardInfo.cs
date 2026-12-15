using MtgDecks.Domain.Decks;

namespace MtgDecks.Domain.Cards;

/// <summary>
/// Dados de uma carta vindos da Scryfall, só com o que as regras e as telas usam.
/// Cartas de duas faces vêm com o nome "Frente // Verso" e o texto das duas faces junto.
/// </summary>
public sealed record CardInfo(
    Guid ScryfallId,
    string Name,
    string TypeLine,
    string? ManaCost,
    decimal Cmc,
    DeckColors Colors,
    DeckColors ColorIdentity,
    IReadOnlyDictionary<string, string> Legalities,
    string? OracleText,
    string? ImageUrl,
    string Layout)
{
    private const string AnyNumberText = "A deck can have any number of cards named";

    /// <summary>Terreno básico (Plains, Island, Swamp, Mountain, Forest, Wastes e os Snow-Covered): sem limite de cópias.</summary>
    public bool IsBasicLand => TypeLine.Contains("Basic", StringComparison.Ordinal) && TypeLine.Contains("Land", StringComparison.Ordinal);

    /// <summary>Exceção ao limite de cópias, como Relentless Rats ("A deck can have any number of cards named...").</summary>
    public bool AnyNumberAllowed => OracleText?.Contains(AnyNumberText, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Pode ser comandante: criatura lendária ou carta que diz "can be your commander".</summary>
    public bool CanBeCommander =>
        (TypeLine.Contains("Legendary", StringComparison.Ordinal) && TypeLine.Contains("Creature", StringComparison.Ordinal))
        || OracleText?.Contains("can be your commander", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Situação no formato: "legal", "not_legal", "restricted" ou "banned". Formato desconhecido = "not_legal".</summary>
    public string LegalityIn(string formatKey) =>
        Legalities.TryGetValue(formatKey, out var legality) ? legality : "not_legal";
}
