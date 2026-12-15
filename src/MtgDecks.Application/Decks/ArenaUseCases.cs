using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;

namespace MtgDecks.Application.Decks;

public sealed record ImportDeckInput(string? Name, DeckFormat? Format, bool IsPublic, string? Text);

/// <summary>Cria um deck a partir de uma lista no formato do MTG Arena (ADR 0012).</summary>
public sealed class ImportDeck(CreateDeck createDeck)
{
    public const string DefaultName = "Deck importado";

    public async Task<DeckResult> ExecuteAsync(Guid userId, ImportDeckInput input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.Text))
        {
            return Invalid("Cole a lista do deck.");
        }
        if (input.Text.Length > ArenaDeckList.MaxTextLength)
        {
            return Invalid($"A lista pode ter no máximo {ArenaDeckList.MaxTextLength} caracteres.");
        }

        var parsed = ArenaDeckList.Parse(input.Text);
        if (parsed.Errors.Count > 0)
        {
            return new DeckResult.Invalid(new Dictionary<string, string[]> { ["text"] = [.. parsed.Errors] });
        }

        var name = string.IsNullOrWhiteSpace(input.Name) ? parsed.DeckName ?? DefaultName : input.Name;
        var deck = new DeckInput(name, null, input.Format, input.IsPublic,
            [.. parsed.Lines.Select(l => new DeckCardInput(l.Name, l.Quantity, l.Zone))]);

        var result = await createDeck.ExecuteAsync(userId, deck, cancellationToken);

        // Os erros das cartas apontam para "cards[i]"; na importação, o campo é o texto colado.
        return result is DeckResult.Invalid invalid
            ? new DeckResult.Invalid(invalid.Errors
                .GroupBy(e => e.Key.StartsWith("cards", StringComparison.Ordinal) ? "text" : e.Key)
                .ToDictionary(g => g.Key, g => g.SelectMany(e => e.Value).ToArray()))
            : result;
    }

    private static DeckResult.Invalid Invalid(string message) =>
        new(new Dictionary<string, string[]> { ["text"] = [message] });
}

/// <summary>Exporta um deck visível para o usuário no formato do MTG Arena.</summary>
public sealed class ExportDeck(GetDeck getDeck)
{
    public async Task<(string Name, string Text)?> ExecuteAsync(Guid? userId, Guid deckId, CancellationToken cancellationToken)
    {
        var view = await getDeck.ExecuteAsync(userId, deckId, cancellationToken);
        if (view is null)
        {
            return null;
        }

        var text = ArenaDeckList.Format(view.Deck.ToCardData(), card =>
            card.ScryfallId is { } id && view.CardData.TryGetValue(id, out var info) ? info.Layout : null);
        return (view.Deck.Name, text);
    }
}
