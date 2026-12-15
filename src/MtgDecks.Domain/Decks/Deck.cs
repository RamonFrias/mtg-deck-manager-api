using MtgDecks.Domain.Formats;

namespace MtgDecks.Domain.Decks;

/// <summary>Nome, descrição, formato e visibilidade do deck.</summary>
public sealed record DeckDetails(string Name, string? Description, DeckFormat Format, bool IsPublic);

/// <summary>
/// Deck de um jogador. Nunca existe fora das regras do formato: criar ou trocar as cartas valida tudo e recusa
/// o que passa de algum máximo (<see cref="DeckRules.Validate"/>). Só o dono edita; quem confere é o caso de uso.
/// </summary>
public sealed class Deck
{
    private readonly List<DeckCard> _cards = [];

    private Deck()
    {
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid OwnerId { get; private set; }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    public DeckFormat Format { get; private set; }

    public bool IsPublic { get; private set; }

    /// <summary>Calculadas pelas cartas (<see cref="DeckRules.ComputeColors"/>); guardadas para filtrar na comunidade.</summary>
    public DeckColors Colors { get; private set; }

    public int MainCount { get; private set; }

    public int SideboardCount { get; private set; }

    public int CommanderCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Muda a cada gravação. O banco usa como controle de concorrência: duas edições ao mesmo tempo não se sobrepõem.</summary>
    public Guid Version { get; private set; }

    public IReadOnlyCollection<DeckCard> Cards => _cards;

    public bool IsComplete => DeckRules.IsComplete(Format, MainCount, CommanderCount);

    public static Deck Create(Guid ownerId, DeckDetails details, IReadOnlyCollection<DeckCardData> cards, DateTimeOffset now)
    {
        var deck = new Deck { Id = Guid.CreateVersion7(), OwnerId = ownerId, CreatedAt = now };
        deck.Apply(details, cards, now);
        return deck;
    }

    public void Update(DeckDetails details, IReadOnlyCollection<DeckCardData> cards, DateTimeOffset now) =>
        Apply(details, cards, now);

    public bool IsOwnedBy(Guid userId) => OwnerId == userId;

    /// <summary>Deck privado só o dono vê.</summary>
    public bool IsVisibleTo(Guid? userId) => IsPublic || (userId is { } id && IsOwnedBy(id));

    public IReadOnlyList<DeckCardData> ToCardData() => [.. _cards.Select(c => c.ToData())];

    private void Apply(DeckDetails details, IReadOnlyCollection<DeckCardData> cards, DateTimeOffset now)
    {
        var name = DeckRules.NormalizeName(details.Name);
        var description = DeckRules.NormalizeDescription(details.Description);
        var problems = DeckRules.ValidateName(name).Concat(DeckRules.ValidateDescription(description)).ToList();
        if (!FormatCatalog.IsKnown(details.Format))
        {
            problems.Add("Formato desconhecido.");
        }
        if (cards.Count > DeckRules.MaxEntries || cards.Any(c => c.Quantity is < 1 or > DeckRules.MaxQuantity))
        {
            problems.Add("Quantidade de cartas fora dos limites.");
        }
        if (cards.GroupBy(c => (c.Name.ToUpperInvariant(), c.Zone)).Any(g => g.Count() > 1))
        {
            problems.Add("A mesma carta aparece duas vezes na mesma zona.");
        }
        if (problems.Count > 0)
        {
            throw new DomainException(string.Join(" ", problems));
        }

        var validation = DeckRules.Validate(details.Format, cards);
        if (!validation.IsValid)
        {
            throw new DomainException(string.Join(" ", validation.Errors.Select(e => e.Message)));
        }

        Name = name;
        Description = description;
        Format = details.Format;
        IsPublic = details.IsPublic;
        Colors = DeckRules.ComputeColors(details.Format, cards);
        MainCount = cards.Where(c => c.Zone == DeckZone.Main).Sum(c => c.Quantity);
        SideboardCount = cards.Where(c => c.Zone == DeckZone.Sideboard).Sum(c => c.Quantity);
        CommanderCount = cards.Where(c => c.Zone == DeckZone.Commander).Sum(c => c.Quantity);
        UpdatedAt = now;
        Version = Guid.NewGuid();

        _cards.Clear();
        _cards.AddRange(cards.Select(c => DeckCard.From(Id, c)));
    }
}

/// <summary>Uma linha do deck: carta, zona e quantidade, com os dados da Scryfall que as regras usam.</summary>
public sealed class DeckCard
{
    private DeckCard()
    {
        Name = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid DeckId { get; private set; }

    public string Name { get; private set; }

    public DeckZone Zone { get; private set; }

    public int Quantity { get; private set; }

    public Guid? ScryfallId { get; private set; }

    public bool IsBasicLand { get; private set; }

    public bool AnyNumberAllowed { get; private set; }

    public bool CanBeCommander { get; private set; }

    public DeckColors Colors { get; private set; }

    public DeckColors ColorIdentity { get; private set; }

    internal static DeckCard From(Guid deckId, DeckCardData data) => new()
    {
        Id = Guid.CreateVersion7(),
        DeckId = deckId,
        Name = data.Name,
        Zone = data.Zone,
        Quantity = data.Quantity,
        ScryfallId = data.ScryfallId,
        IsBasicLand = data.IsBasicLand,
        AnyNumberAllowed = data.AnyNumberAllowed,
        CanBeCommander = data.CanBeCommander,
        Colors = data.Colors,
        ColorIdentity = data.ColorIdentity,
    };

    public DeckCardData ToData() =>
        new(Name, Zone, Quantity, ScryfallId, IsBasicLand, AnyNumberAllowed, CanBeCommander, Colors, ColorIdentity);
}
