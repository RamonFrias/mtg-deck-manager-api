using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MtgDecks.Domain.Decks;

/// <summary>
/// Lista de deck no formato de texto do MTG Arena (ADR 0012): uma carta por linha ("4 Lightning Bolt (M10) 146"), com as
/// seções "Commander", "Deck" e "Sideboard". A coleção e o número da impressão são aceitos e ignorados.
/// </summary>
public static partial class ArenaDeckList
{
    public const int MaxTextLength = 20_000;

    public sealed record Line(string Name, int Quantity, DeckZone Zone);

    public sealed record ParseResult(IReadOnlyList<Line> Lines, IReadOnlyList<string> Errors, string? DeckName);

    [GeneratedRegex(@"^(?<qty>\d{1,4})x?\s+(?<name>.+?)(?:\s+\((?<set>[A-Za-z0-9]{2,6})\)(?:\s+\S+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex CardLine();

    /// <summary>
    /// Lê o texto. Sem seções, uma linha em branco depois das cartas separa o sideboard (formato antigo do Arena).
    /// A seção "Companion" é ignorada: o companheiro também vem no sideboard, e companheiros estão fora do MVP (ADR 0005).
    /// </summary>
    public static ParseResult Parse(string? text)
    {
        var lines = new List<Line>();
        var errors = new List<string>();
        string? deckName = null;

        var zone = DeckZone.Main;
        var explicitSections = false;
        var section = "deck";
        var lineNumber = 0;

        foreach (var raw in (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            lineNumber++;
            var line = raw.Trim();

            if (line.Length == 0)
            {
                // Formato antigo: deck, linha em branco, sideboard.
                if (!explicitSections && zone == DeckZone.Main && lines.Count > 0)
                {
                    zone = DeckZone.Sideboard;
                }
                continue;
            }
            if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#'))
            {
                continue;
            }

            switch (line.ToLowerInvariant())
            {
                case "deck":
                    (explicitSections, section, zone) = (true, "deck", DeckZone.Main);
                    continue;
                case "sideboard":
                    (explicitSections, section, zone) = (true, "sideboard", DeckZone.Sideboard);
                    continue;
                case "commander":
                    (explicitSections, section, zone) = (true, "commander", DeckZone.Commander);
                    continue;
                case "companion":
                case "about":
                    (explicitSections, section) = (true, line.ToLowerInvariant());
                    continue;
            }

            if (section == "about")
            {
                if (line.StartsWith("Name ", StringComparison.OrdinalIgnoreCase))
                {
                    deckName = line[5..].Trim();
                }
                continue;
            }
            if (section == "companion")
            {
                continue;
            }

            var match = CardLine().Match(line);
            if (!match.Success)
            {
                errors.Add($"Linha {lineNumber}: não entendi \"{Shorten(line)}\". Use \"quantidade nome\", como \"4 Lightning Bolt\".");
                continue;
            }

            var quantity = int.Parse(match.Groups["qty"].Value, CultureInfo.InvariantCulture);
            if (quantity is < 1 or > DeckRules.MaxQuantity)
            {
                errors.Add($"Linha {lineNumber}: a quantidade vai de 1 a {DeckRules.MaxQuantity}.");
                continue;
            }
            lines.Add(new Line(match.Groups["name"].Value.Trim(), quantity, zone));
        }

        if (lines.Count == 0 && errors.Count == 0)
        {
            errors.Add("A lista não tem nenhuma carta.");
        }
        return new ParseResult(lines, errors, string.IsNullOrWhiteSpace(deckName) ? null : deckName);
    }

    /// <summary>
    /// Escreve o deck no formato do Arena, sem coleção nem número (o Arena escolhe a impressão).
    /// </summary>
    /// <param name="layoutOf">Layout da Scryfall de cada carta, ou null se não souber; decide o nome que o Arena entende.</param>
    public static string Format(IReadOnlyCollection<DeckCardData> cards, Func<DeckCardData, string?> layoutOf)
    {
        var text = new StringBuilder();
        foreach (var (zone, header) in new[] { (DeckZone.Commander, "Commander"), (DeckZone.Main, "Deck"), (DeckZone.Sideboard, "Sideboard") })
        {
            var inZone = cards.Where(c => c.Zone == zone).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (inZone.Count == 0)
            {
                continue;
            }
            if (text.Length > 0)
            {
                text.Append('\n');
            }
            text.Append(header).Append('\n');
            foreach (var card in inZone)
            {
                text.Append(card.Quantity.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(ArenaName(card.Name, layoutOf(card))).Append('\n');
            }
        }
        return text.ToString();
    }

    /// <summary>
    /// O Arena usa o nome completo só nas cartas divididas ("Fire // Ice"); nas de duas faces, aventura e afins, só a
    /// frente ("Delver of Secrets"). Sem saber o layout, mantém o nome completo.
    /// </summary>
    public static string ArenaName(string name, string? layout) =>
        layout is null or "split" or "aftermath" || !name.Contains(" // ", StringComparison.Ordinal)
            ? name
            : name[..name.IndexOf(" // ", StringComparison.Ordinal)];

    private static string Shorten(string line) => line.Length <= 60 ? line : line[..60] + "...";
}
