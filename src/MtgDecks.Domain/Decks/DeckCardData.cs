namespace MtgDecks.Domain.Decks;

/// <summary>
/// Uma linha do deck com os dados da carta que as regras usam, preenchidos pelo backend com a Scryfall (ADR 0005).
/// <see cref="ScryfallId"/> null = a Scryfall estava fora do ar ao salvar e a carta não foi conferida.
/// </summary>
public sealed record DeckCardData(
    string Name,
    DeckZone Zone,
    int Quantity,
    Guid? ScryfallId,
    bool IsBasicLand,
    bool AnyNumberAllowed,
    bool CanBeCommander,
    DeckColors Colors,
    DeckColors ColorIdentity);

/// <summary>Um problema do deck: erro (bloqueia o salvamento) ou aviso (o deck salva). <see cref="Code"/> é estável para os clientes.</summary>
public sealed record DeckIssue(string Code, string Message, string? CardName = null);

/// <summary>Resultado da validação: os erros impedem salvar; os avisos só informam (ADR 0005).</summary>
public sealed record DeckValidation(IReadOnlyList<DeckIssue> Errors, IReadOnlyList<DeckIssue> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}
