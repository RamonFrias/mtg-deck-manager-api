using MtgDecks.Application.Cards;
using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Application.Decks;

/// <summary>Monta o <see cref="DeckView"/>: dono, dados atuais das cartas e avisos recalculados (ADR 0005).</summary>
public sealed class DeckViewBuilder(IDeckRepository decks, ICardCatalog catalog)
{
    public async Task<DeckView> BuildAsync(Deck deck, CancellationToken cancellationToken)
    {
        var cards = deck.ToCardData();
        var ids = cards.Where(c => c.ScryfallId is not null).Select(c => c.ScryfallId!.Value).ToList();

        IReadOnlyDictionary<Guid, CardInfo>? data;
        try
        {
            data = ids.Count == 0 ? new Dictionary<Guid, CardInfo>() : await catalog.GetByIdsAsync(ids, cancellationToken);
        }
        catch (CardCatalogUnavailableException)
        {
            data = null; // o deck aparece assim mesmo, sem imagens e com o aviso de que a legalidade não foi conferida
        }

        var warnings = DeckRules.Validate(deck.Format, cards).Warnings
            .Concat(DeckRules.CardWarnings(deck.Format, cards, data))
            .ToList();
        var owner = await decks.GetUserNameAsync(deck.OwnerId, cancellationToken);
        return new DeckView(deck, owner, warnings, data ?? new Dictionary<Guid, CardInfo>());
    }
}
