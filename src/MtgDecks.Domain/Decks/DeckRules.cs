using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Formats;
using MtgDecks.Domain.Users;

namespace MtgDecks.Domain.Decks;

/// <summary>
/// Regras do deck (ADR 0005 e 0009). Passar de um máximo é erro e bloqueia o salvamento; ficar abaixo do mínimo e o que
/// depende dos dados atuais da Scryfall são avisos. A validação devolve todos os problemas de uma vez.
/// </summary>
public static class DeckRules
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int CardNameMaxLength = 200;

    /// <summary>Limites técnicos contra abuso (não são regra do Magic): linhas por deck e cópias por linha.</summary>
    public const int MaxEntries = 250;

    public const int MaxQuantity = 250;

    // ---------- nome e descrição ----------

    public static string NormalizeName(string? name) => (name ?? string.Empty).Trim();

    public static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    public static IReadOnlyList<string> ValidateName(string name)
    {
        if (name.Length == 0)
        {
            return ["Informe o nome do deck."];
        }
        return AccountRules.CountCharacters(name) > NameMaxLength
            ? [$"O nome do deck pode ter no máximo {NameMaxLength} caracteres."]
            : [];
    }

    public static IReadOnlyList<string> ValidateDescription(string? description) =>
        description is not null && AccountRules.CountCharacters(description) > DescriptionMaxLength
            ? [$"A descrição pode ter no máximo {DescriptionMaxLength} caracteres."]
            : [];

    // ---------- regras do formato ----------

    public static DeckValidation Validate(DeckFormat format, IReadOnlyCollection<DeckCardData> cards)
    {
        var rules = FormatCatalog.Get(format);
        var errors = new List<DeckIssue>();
        var warnings = new List<DeckIssue>();

        var main = Count(cards, DeckZone.Main);
        var sideboard = Count(cards, DeckZone.Sideboard);
        var commanders = Count(cards, DeckZone.Commander);
        var mainWithCommander = main + commanders; // no Commander as 100 cartas contam o comandante

        if (rules.MaxMainDeck is { } max && mainWithCommander > max)
        {
            errors.Add(new("main_over_max", rules.HasCommander
                ? $"O {rules.DisplayName} tem exatamente {max} cartas, contando o comandante; este deck tem {mainWithCommander}."
                : $"O deck principal pode ter no máximo {max} cartas; tem {mainWithCommander}."));
        }
        else if (rules.MinMainDeck is { } min && mainWithCommander < min)
        {
            warnings.Add(new("below_min", rules.HasCommander
                ? $"Deck incompleto: o {rules.DisplayName} tem exatamente {min} cartas, contando o comandante; este deck tem {mainWithCommander}."
                : $"Deck incompleto: o mínimo do {rules.DisplayName} é {min} cartas no deck principal; tem {main}."));
        }

        if (rules.MaxSideboard == 0 && sideboard > 0)
        {
            errors.Add(new("sideboard_not_allowed", $"O {rules.DisplayName} não tem sideboard."));
        }
        else if (rules.MaxSideboard is { } maxSide && sideboard > maxSide)
        {
            errors.Add(new("sideboard_over_max", $"O sideboard pode ter no máximo {maxSide} cartas; tem {sideboard}."));
        }

        if (!rules.HasCommander && commanders > 0)
        {
            errors.Add(new("commander_not_allowed", $"O {rules.DisplayName} não tem comandante."));
        }
        else if (rules.HasCommander && commanders > 1)
        {
            errors.Add(new("too_many_commanders", $"O {rules.DisplayName} tem 1 comandante; este deck tem {commanders}."));
        }
        else if (rules.HasCommander && commanders == 0)
        {
            warnings.Add(new("missing_commander", "Escolha o comandante do deck."));
        }

        if (rules.MaxCopies is { } maxCopies)
        {
            // As cópias somam todas as zonas e são contadas pelo nome: impressões diferentes são a mesma carta.
            foreach (var group in cards
                .Where(c => !c.IsBasicLand && !c.AnyNumberAllowed)
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                var copies = group.Sum(c => c.Quantity);
                if (copies > maxCopies)
                {
                    errors.Add(new("too_many_copies", rules.Singleton
                        ? $"{group.Key}: o {rules.DisplayName} só aceita 1 cópia de cada carta (exceto terrenos básicos); tem {copies}."
                        : $"{group.Key}: no máximo {maxCopies} cópias; tem {copies}.", group.Key));
                }
            }
        }

        return new DeckValidation(errors, warnings);
    }

    /// <summary>
    /// Avisos que dependem dos dados atuais da Scryfall: legalidade, restritas, Pauper, comandante e identidade de cor.
    /// São recalculados a cada leitura, então uma carta banida depois passa a gerar aviso (ADR 0005).
    /// </summary>
    /// <param name="currentData">Dados atuais por ScryfallId; null = a Scryfall não respondeu.</param>
    public static IReadOnlyList<DeckIssue> CardWarnings(
        DeckFormat format, IReadOnlyCollection<DeckCardData> cards, IReadOnlyDictionary<Guid, CardInfo>? currentData)
    {
        var rules = FormatCatalog.Get(format);
        var warnings = new List<DeckIssue>();

        // Básico reconhecido pelo nome com a Scryfall fora do ar não precisa de aviso: não tem como estar errado.
        foreach (var card in cards.Where(c => c.ScryfallId is null && !c.IsBasicLand))
        {
            warnings.Add(new("card_unverified", $"{card.Name}: não foi possível conferir a carta na Scryfall.", card.Name));
        }

        if (currentData is null)
        {
            if (rules.ScryfallLegalityKey is not null || rules.HasCommander)
            {
                warnings.Add(new("legality_unavailable", "Não foi possível conferir a legalidade das cartas agora (Scryfall fora do ar)."));
            }
            return warnings;
        }

        CardInfo? Data(DeckCardData card) =>
            card.ScryfallId is { } id && currentData.TryGetValue(id, out var info) ? info : null;

        if (rules.ScryfallLegalityKey is { } key)
        {
            foreach (var group in cards.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Select(Data).FirstOrDefault(d => d is not null) is not { } info)
                {
                    continue;
                }

                var name = group.Key;
                switch (info.LegalityIn(key))
                {
                    case "legal":
                        break;
                    case "restricted":
                        var copies = group.Sum(c => c.Quantity);
                        if (copies > 1)
                        {
                            warnings.Add(new("restricted", $"{name} é restrita no {rules.DisplayName}: só 1 cópia; tem {copies}.", name));
                        }
                        break;
                    case "banned":
                        warnings.Add(new("banned", $"{name} é banida no {rules.DisplayName}.", name));
                        break;
                    default:
                        warnings.Add(new("not_legal", format == DeckFormat.Pauper
                            ? $"{name} nunca teve impressão comum; não vale no Pauper."
                            : $"{name} não é legal no {rules.DisplayName}.", name));
                        break;
                }
            }
        }

        if (rules.HasCommander)
        {
            var commanders = cards.Where(c => c.Zone == DeckZone.Commander).ToList();
            foreach (var commander in commanders.Where(c => Data(c) is { CanBeCommander: false }))
            {
                warnings.Add(new("invalid_commander",
                    $"{commander.Name} não pode ser comandante: precisa ser uma criatura lendária.", commander.Name));
            }

            if (commanders.Count == 1)
            {
                var identity = commanders[0].ColorIdentity;
                foreach (var card in cards.Where(c => c.Zone == DeckZone.Main && (c.ColorIdentity & ~identity) != 0))
                {
                    warnings.Add(new("outside_color_identity",
                        $"{card.Name} está fora da identidade de cor do comandante.", card.Name));
                }
            }
        }

        return warnings;
    }

    /// <summary>
    /// Cores do deck, calculadas pelas cartas (decisão do Ramon, ADR 0009). No Commander, a identidade de cor do comandante;
    /// nos outros formatos, as cores das cartas do deck principal (terrenos são incolores, então não pintam o deck).
    /// </summary>
    public static DeckColors ComputeColors(DeckFormat format, IReadOnlyCollection<DeckCardData> cards)
    {
        var commanders = cards.Where(c => c.Zone == DeckZone.Commander).ToList();
        if (FormatCatalog.Get(format).HasCommander && commanders.Count > 0)
        {
            return commanders.Aggregate(DeckColors.Colorless, (colors, c) => colors | c.ColorIdentity);
        }
        return cards
            .Where(c => c.Zone is DeckZone.Main or DeckZone.Commander)
            .Aggregate(DeckColors.Colorless, (colors, c) => colors | c.Colors);
    }

    /// <summary>Deck completo: atingiu o mínimo do formato e, se for Commander, tem comandante.</summary>
    public static bool IsComplete(DeckFormat format, int main, int commanders)
    {
        var rules = FormatCatalog.Get(format);
        return (rules.MinMainDeck is not { } min || main + commanders >= min) && (!rules.HasCommander || commanders == 1);
    }

    private static int Count(IEnumerable<DeckCardData> cards, DeckZone zone) =>
        cards.Where(c => c.Zone == zone).Sum(c => c.Quantity);
}
