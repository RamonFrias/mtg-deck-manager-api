using Microsoft.EntityFrameworkCore;
using MtgDecks.Application.Decks;
using MySql.Data.MySqlClient;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Infrastructure.Persistence;

internal sealed class DeckRepository(AppDbContext db) : IDeckRepository
{
    public Task<Deck?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.Decks.Include(d => d.Cards).FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public void Add(Deck deck) => db.Decks.Add(deck);

    public void Remove(Deck deck) => db.Decks.Remove(deck);

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DeckConflictException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: 1062 })
        {
            // Duas edições trocando as mesmas cartas ao mesmo tempo esbarram no índice único (DeckId, Name, Zone).
            throw new DeckConflictException(ex);
        }
    }

    public async Task<string> GetUserNameAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Users.Where(u => u.Id == userId).Select(u => u.UserName).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

    public async Task<IReadOnlyList<DeckSummary>> ListByOwnerAsync(Guid ownerId, CancellationToken cancellationToken) =>
        await WithOwner(db.Decks.Where(d => d.OwnerId == ownerId))
            .OrderByDescending(x => x.Deck.UpdatedAt)
            .Select(ToSummary)
            .ToListAsync(cancellationToken);

    public async Task<PagedResult<DeckSummary>> ListPublicAsync(PublicDeckQuery query, CancellationToken cancellationToken)
    {
        var decks = db.Decks.Where(d => d.IsPublic);
        if (query.Format is { } format)
        {
            decks = decks.Where(d => d.Format == format);
        }
        if (query.ColorlessOnly)
        {
            decks = decks.Where(d => d.Colors == DeckColors.Colorless);
        }
        else if (query.Colors != DeckColors.Colorless)
        {
            var mask = (int)query.Colors;
            decks = decks.Where(d => ((int)d.Colors & mask) == mask);
        }
        if (!string.IsNullOrWhiteSpace(query.Name))
        {
            var pattern = LikePattern(query.Name);
            decks = decks.Where(d => EF.Functions.Like(d.Name, pattern, LikeEscape));
        }

        var withOwner = WithOwner(decks);
        if (!string.IsNullOrWhiteSpace(query.Owner))
        {
            var pattern = LikePattern(query.Owner);
            withOwner = withOwner.Where(x => EF.Functions.Like(x.OwnerUserName, pattern, LikeEscape));
        }

        var total = await withOwner.CountAsync(cancellationToken);
        var items = await withOwner
            .OrderByDescending(x => x.Deck.UpdatedAt)
            .ThenByDescending(x => x.Deck.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(ToSummary)
            .ToListAsync(cancellationToken);
        return new PagedResult<DeckSummary>(items, query.Page, query.PageSize, total);
    }

    /// <summary>Com inicializador de propriedades, não construtor: o EF só traduz filtro e ordem sobre membros assim.</summary>
    private sealed class DeckWithOwner
    {
        public required Deck Deck { get; init; }

        public required string OwnerUserName { get; init; }
    }

    /// <summary>Filtros e ordem ficam antes da projeção para o <see cref="DeckSummary"/>.</summary>
    private IQueryable<DeckWithOwner> WithOwner(IQueryable<Deck> decks) =>
        from d in decks
        join u in db.Users on d.OwnerId equals u.Id
        select new DeckWithOwner { Deck = d, OwnerUserName = u.UserName! };

    private static readonly System.Linq.Expressions.Expression<Func<DeckWithOwner, DeckSummary>> ToSummary = x =>
        new DeckSummary(x.Deck.Id, x.Deck.Name, x.Deck.Format, x.Deck.IsPublic, x.Deck.Colors, x.Deck.MainCount,
            x.Deck.SideboardCount, x.Deck.CommanderCount, x.Deck.OwnerId, x.OwnerUserName, x.Deck.UpdatedAt);

    /// <summary>
    /// Caractere de escape do LIKE. Não é a barra: no MySQL ela já escapa dentro do literal, e o provider gera
    /// <c>ESCAPE '\'</c>, que dá erro de sintaxe.
    /// </summary>
    private const string LikeEscape = "!";

    /// <summary>"Contém", com os curingas do LIKE (%, _) e o próprio escape escapados: o texto do usuário é só texto.</summary>
    private static string LikePattern(string text) =>
        "%" + text.Trim().Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
}
