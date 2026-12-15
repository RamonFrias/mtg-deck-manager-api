namespace MtgDecks.Domain.Formats;

/// <summary>Formatos de deck do MVP (ADR 0005). Valores explícitos porque são gravados como int no banco.</summary>
public enum DeckFormat
{
    Standard = 1,
    Pioneer = 2,
    Modern = 3,
    Legacy = 4,
    Vintage = 5,
    Pauper = 6,
    Commander = 7,
    Limited = 8,
    Casual = 9,
}
