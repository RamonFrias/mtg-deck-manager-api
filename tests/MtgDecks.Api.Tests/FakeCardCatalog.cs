using MtgDecks.Application.Cards;
using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Api.Tests;

/// <summary>
/// Catálogo em memória para os testes de integração: nunca chamam a Scryfall de verdade (skill scryfall).
/// Um nome que contém <see cref="FailureMarker"/> simula a Scryfall fora do ar.
/// </summary>
public sealed class FakeCardCatalog : ICardCatalog
{
    public const string FailureMarker = "scryfall-fora";

    private static readonly Dictionary<string, string> s_allLegal = Legal(
        "standard", "pioneer", "modern", "legacy", "vintage", "pauper", "commander");

    public static readonly IReadOnlyList<CardInfo> Cards =
    [
        Card("Lightning Bolt", "Instant", "{R}", "R", "R", Legal("modern", "legacy", "vintage", "pauper", "commander")),
        Card("Counterspell", "Instant", "{U}{U}", "U", "U", Legal("legacy", "vintage", "pauper", "commander")),
        Card("Llanowar Elves", "Creature — Elf Druid", "{G}", "G", "G", s_allLegal),
        Card("Grizzly Bears", "Creature — Bear", "{1}{G}", "G", "G", Legal("legacy", "vintage", "commander")),
        Card("Thoughtseize", "Sorcery", "{B}", "B", "B", Legal("pioneer", "modern", "legacy", "vintage", "commander")),
        Card("Sol Ring", "Artifact", "{1}", "", "", new() { ["commander"] = "legal", ["vintage"] = "restricted", ["legacy"] = "banned" }),
        Card("Black Lotus", "Artifact", "{0}", "", "", new() { ["vintage"] = "restricted", ["commander"] = "banned", ["legacy"] = "banned" }),
        Card("Relentless Rats", "Creature — Rat", "{1}{B}{B}", "B", "B", Legal("modern", "legacy", "vintage", "commander"),
            "Relentless Rats gets +1/+1 for each other creature you control named Relentless Rats.\nA deck can have any number of cards named Relentless Rats."),
        Card("Atraxa, Praetors' Voice", "Legendary Creature — Phyrexian Angel Horror", "{G}{W}{U}{B}", "WUBG", "WUBG", Legal("legacy", "vintage", "commander")),
        Card("Delver of Secrets // Insectile Aberration", "Creature — Human Wizard // Creature — Human Insect", "{U}", "U", "U", s_allLegal, layout: "transform"),
        Card("Fire // Ice", "Instant // Instant", "{1}{R} // {1}{U}", "UR", "UR", Legal("legacy", "vintage", "commander"), layout: "split"),
        Card("Mountain", "Basic Land — Mountain", null, "", "R", s_allLegal),
        Card("Island", "Basic Land — Island", null, "", "U", s_allLegal),
        Card("Forest", "Basic Land — Forest", null, "", "G", s_allLegal),
        Card("Snow-Covered Forest", "Basic Snow Land — Forest", null, "", "G", Legal("modern", "legacy", "vintage", "pauper", "commander")),
    ];

    public static CardInfo Get(string name) => Cards.Single(c => c.Name == name);

    public Task<IReadOnlyList<string>> AutocompleteAsync(string query, CancellationToken cancellationToken)
    {
        FailIfMarked(query);
        IReadOnlyList<string> names = query.Trim().Length < 2
            ? []
            : [.. Cards.Where(c => c.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)).Select(c => c.Name).Take(20)];
        return Task.FromResult(names);
    }

    public Task<CardInfo?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        FailIfMarked(name);
        return Task.FromResult(Find(name.Trim()));
    }

    public Task<CardLookup> FindByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        foreach (var name in names)
        {
            FailIfMarked(name);
        }

        var found = new Dictionary<string, CardInfo>(StringComparer.OrdinalIgnoreCase);
        var notFound = new List<string>();
        foreach (var name in names.Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Find(name) is { } card)
            {
                found[name] = card;
            }
            else
            {
                notFound.Add(name);
            }
        }
        return Task.FromResult(new CardLookup(found, notFound));
    }

    public Task<IReadOnlyDictionary<Guid, CardInfo>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, CardInfo> result = Cards.Where(c => ids.Contains(c.ScryfallId)).ToDictionary(c => c.ScryfallId);
        return Task.FromResult(result);
    }

    private static CardInfo? Find(string name) => Cards.FirstOrDefault(c =>
        string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
        || c.Name.Split(" // ").Any(face => string.Equals(face, name, StringComparison.OrdinalIgnoreCase)));

    private static void FailIfMarked(string text)
    {
        if (text.Contains(FailureMarker, StringComparison.OrdinalIgnoreCase))
        {
            throw new CardCatalogUnavailableException("A Scryfall não respondeu. Tente de novo em instantes.");
        }
    }

    private static Dictionary<string, string> Legal(params string[] formats)
    {
        var all = new[] { "standard", "pioneer", "modern", "legacy", "vintage", "pauper", "commander" };
        return all.ToDictionary(f => f, f => formats.Contains(f) ? "legal" : "not_legal");
    }

    private static CardInfo Card(
        string name, string typeLine, string? manaCost, string colors, string identity,
        Dictionary<string, string> legalities, string? oracle = null, string layout = "normal") =>
        new(
            DeterministicId(name),
            name,
            typeLine,
            manaCost,
            0,
            DeckColorSymbols.FromSymbols(colors.Select(c => c.ToString())),
            DeckColorSymbols.FromSymbols(identity.Select(c => c.ToString())),
            legalities,
            oracle,
            $"https://cards.scryfall.io/normal/{DeterministicId(name)}.jpg",
            layout);

    /// <summary>Id fixo por nome, para os testes poderem conferir o ScryfallId gravado.</summary>
    private static Guid DeterministicId(string name) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
}
