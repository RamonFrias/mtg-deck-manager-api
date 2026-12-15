using MtgDecks.Domain.Cards;

namespace MtgDecks.Application.Cards;

/// <summary>
/// Catálogo de cartas (Scryfall, na Infrastructure). Os clientes nunca chamam a Scryfall direto: tudo passa por aqui,
/// com cache e limite de taxa num lugar só (skill scryfall).
/// </summary>
public interface ICardCatalog
{
    /// <summary>Até 20 nomes de carta que começam com (ou contêm) o texto.</summary>
    Task<IReadOnlyList<string>> AutocompleteAsync(string query, CancellationToken cancellationToken);

    /// <summary>A carta com esse nome exato (sem diferenciar maiúsculas) ou, se não houver, a mais parecida. Null se não achar.</summary>
    Task<CardInfo?> FindByNameAsync(string name, CancellationToken cancellationToken);

    /// <summary>Várias cartas pelo nome exato. As que a Scryfall não reconhece voltam em <see cref="CardLookup.NotFound"/>.</summary>
    Task<CardLookup> FindByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>Várias cartas pelo ScryfallId. Ids que não existem mais ficam de fora do resultado.</summary>
    Task<IReadOnlyDictionary<Guid, CardInfo>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}

/// <summary>
/// Resultado de uma busca por nomes. As chaves de <see cref="Found"/> são os nomes pedidos, sem diferenciar maiúsculas.
/// <see cref="Unchecked"/>: nomes que ficaram sem conferir para não estourar o limite de chamadas à Scryfall; quem usa
/// trata como "não conferida", não como "não existe".
/// </summary>
public sealed record CardLookup(
    IReadOnlyDictionary<string, CardInfo> Found, IReadOnlyList<string> NotFound, IReadOnlyList<string>? Unchecked = null);

/// <summary>A Scryfall não respondeu (fora do ar, lenta demais ou limitando as chamadas).</summary>
public sealed class CardCatalogUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
