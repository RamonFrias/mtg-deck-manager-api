using MtgDecks.Application.Cards;
using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Application.Decks;

/// <summary>
/// Confere a entrada das cartas e completa cada uma com os dados da Scryfall (ADR 0005): nome oficial, ScryfallId,
/// básico, exceção ao limite de cópias, se pode ser comandante e cores. Linhas repetidas na mesma zona são somadas.
/// Com a Scryfall fora do ar, o deck salva assim mesmo: os básicos são reconhecidos pelo nome e as outras cartas ficam
/// marcadas como não conferidas.
/// </summary>
public sealed class DeckCardResolver(ICardCatalog catalog)
{
    private static readonly Dictionary<string, DeckColors> s_basicLands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Plains"] = DeckColors.White,
        ["Island"] = DeckColors.Blue,
        ["Swamp"] = DeckColors.Black,
        ["Mountain"] = DeckColors.Red,
        ["Forest"] = DeckColors.Green,
        ["Wastes"] = DeckColors.Colorless,
        ["Snow-Covered Plains"] = DeckColors.White,
        ["Snow-Covered Island"] = DeckColors.Blue,
        ["Snow-Covered Swamp"] = DeckColors.Black,
        ["Snow-Covered Mountain"] = DeckColors.Red,
        ["Snow-Covered Forest"] = DeckColors.Green,
        ["Snow-Covered Wastes"] = DeckColors.Colorless,
    };

    public sealed record Resolution(IReadOnlyList<DeckCardData> Cards, IReadOnlyDictionary<string, string[]> Errors);

    public async Task<Resolution> ResolveAsync(IReadOnlyList<DeckCardInput>? input, CancellationToken cancellationToken)
    {
        var cards = input ?? [];
        var errors = new Dictionary<string, string[]>();

        if (cards.Count > DeckRules.MaxEntries)
        {
            errors["cards"] = [$"O deck pode ter no máximo {DeckRules.MaxEntries} linhas de cartas."];
            return new Resolution([], errors);
        }

        for (var i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            var name = card.Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                errors[$"cards[{i}].name"] = ["Informe o nome da carta."];
            }
            else if (name.Length > DeckRules.CardNameMaxLength)
            {
                errors[$"cards[{i}].name"] = [$"O nome da carta pode ter no máximo {DeckRules.CardNameMaxLength} caracteres."];
            }
            if (card.Quantity is < 1 or > DeckRules.MaxQuantity)
            {
                errors[$"cards[{i}].quantity"] = [$"A quantidade vai de 1 a {DeckRules.MaxQuantity}."];
            }
            if (!Enum.IsDefined(card.Zone))
            {
                errors[$"cards[{i}].zone"] = ["Zona desconhecida."];
            }
        }
        if (errors.Count > 0)
        {
            return new Resolution([], errors);
        }

        var names = cards.Select(c => c.Name!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        CardLookup? lookup;
        try
        {
            lookup = await catalog.FindByNamesAsync(names, cancellationToken);
        }
        catch (CardCatalogUnavailableException)
        {
            lookup = null;
        }

        if (lookup is not null)
        {
            for (var i = 0; i < cards.Count; i++)
            {
                if (lookup.NotFound.Contains(cards[i].Name!.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    errors[$"cards[{i}].name"] = [$"Carta não encontrada: {cards[i].Name!.Trim()}."];
                }
            }
            if (errors.Count > 0)
            {
                return new Resolution([], errors);
            }
        }

        var resolved = cards
            .Select(c => ToData(c, lookup))
            .GroupBy(c => (Name: c.Name.ToUpperInvariant(), c.Zone))
            .Select(g => g.First() with { Quantity = g.Sum(c => c.Quantity) })
            .ToList();

        if (resolved.Any(c => c.Quantity > DeckRules.MaxQuantity))
        {
            errors["cards"] = [$"Cada carta pode ter no máximo {DeckRules.MaxQuantity} cópias por zona."];
        }
        return new Resolution(resolved, errors);
    }

    private static DeckCardData ToData(DeckCardInput input, CardLookup? lookup)
    {
        var name = input.Name!.Trim();
        if (lookup is not null && lookup.Found.TryGetValue(name, out var info))
        {
            return new DeckCardData(info.Name, input.Zone, input.Quantity, info.ScryfallId, info.IsBasicLand,
                info.AnyNumberAllowed, info.CanBeCommander, info.Colors, info.ColorIdentity);
        }

        // Scryfall fora do ar (ADR 0005): básicos pela lista de nomes; o resto sem exceções e marcado como não conferido.
        return s_basicLands.TryGetValue(name, out var identity)
            ? new DeckCardData(BasicName(name), input.Zone, input.Quantity, null, true, false, false, DeckColors.Colorless, identity)
            : new DeckCardData(name, input.Zone, input.Quantity, null, false, false, false, DeckColors.Colorless, DeckColors.Colorless);
    }

    private static string BasicName(string name) => s_basicLands.Keys.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
}
