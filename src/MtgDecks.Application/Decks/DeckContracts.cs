using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;

namespace MtgDecks.Application.Decks;

/// <summary>Dados do deck como chegam do cliente: as cartas vêm só pelo nome; o resto a API busca na Scryfall.</summary>
public sealed record DeckInput(string? Name, string? Description, DeckFormat? Format, bool IsPublic, IReadOnlyList<DeckCardInput>? Cards);

public sealed record DeckCardInput(string? Name, int Quantity, DeckZone Zone = DeckZone.Main);

/// <summary>O deck pronto para mostrar: avisos recalculados e os dados atuais das cartas (vazio se a Scryfall não respondeu).</summary>
public sealed record DeckView(
    Deck Deck,
    string OwnerUserName,
    IReadOnlyList<DeckIssue> Warnings,
    IReadOnlyDictionary<Guid, CardInfo> CardData);

/// <summary>Resumo para listas (meus decks, comunidade), sem as cartas.</summary>
public sealed record DeckSummary(
    Guid Id,
    string Name,
    DeckFormat Format,
    bool IsPublic,
    DeckColors Colors,
    int MainCount,
    int SideboardCount,
    int CommanderCount,
    Guid OwnerId,
    string OwnerUserName,
    DateTimeOffset UpdatedAt)
{
    public bool IsComplete => DeckRules.IsComplete(Format, MainCount, CommanderCount);
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

/// <summary>Resultado dos casos de uso de deck; o endpoint traduz cada caso para um status HTTP.</summary>
public abstract record DeckResult
{
    private DeckResult()
    {
    }

    public sealed record Success(DeckView View) : DeckResult;

    /// <summary>Entrada inválida (400): chave = campo, como "name" ou "cards[2].name".</summary>
    public sealed record Invalid(IReadOnlyDictionary<string, string[]> Errors) : DeckResult;

    /// <summary>O deck passa de algum máximo do formato (422). Os avisos vão junto para o cliente mostrar tudo.</summary>
    public sealed record RulesViolated(DeckValidation Validation) : DeckResult;

    /// <summary>Não existe ou é privado de outra pessoa (404, para não revelar que existe).</summary>
    public sealed record NotFound : DeckResult;

    /// <summary>Deck público de outra pessoa (403).</summary>
    public sealed record Forbidden : DeckResult;

    /// <summary>O deck mudou em outro lugar entre a leitura e a gravação (409).</summary>
    public sealed record Conflict : DeckResult;
}
