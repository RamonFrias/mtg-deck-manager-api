using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;

namespace MtgDecks.Application.Decks;

/// <summary>Acesso aos decks (EF Core na Infrastructure).</summary>
public interface IDeckRepository
{
    /// <summary>O deck com as cartas, rastreado para alteração.</summary>
    Task<Deck?> GetAsync(Guid id, CancellationToken cancellationToken);

    void Add(Deck deck);

    void Remove(Deck deck);

    /// <summary>Grava. Lança <see cref="DeckConflictException"/> se o deck mudou ou sumiu desde que foi lido.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    Task<string> GetUserNameAsync(Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeckSummary>> ListByOwnerAsync(Guid ownerId, CancellationToken cancellationToken);

    Task<PagedResult<DeckSummary>> ListPublicAsync(PublicDeckQuery query, CancellationToken cancellationToken);
}

/// <summary>O deck foi alterado ou excluído por outra requisição entre a leitura e a gravação.</summary>
public sealed class DeckConflictException(Exception? innerException = null)
    : Exception("O deck foi alterado em outro lugar. Recarregue e tente de novo.", innerException);

/// <summary>Filtros da comunidade (ADR 0009). Cores: o deck tem todas as marcadas; <see cref="ColorlessOnly"/> = só incolores.</summary>
public sealed record PublicDeckQuery(
    DeckFormat? Format,
    DeckColors Colors,
    bool ColorlessOnly,
    string? Name,
    string? Owner,
    int Page,
    int PageSize);
