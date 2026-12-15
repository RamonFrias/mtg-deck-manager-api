using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Application.Cards;
using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Api.Endpoints;

/// <summary>Cartas pela Scryfall, sempre via esta API (skill scryfall). Só para quem está logado: protege a cota da Scryfall.</summary>
internal static class CardEndpoints
{
    public const int MaxQueryLength = 150;

    public sealed record CardResponse(
        Guid ScryfallId,
        string Name,
        string TypeLine,
        string? ManaCost,
        decimal Cmc,
        IReadOnlyList<string> Colors,
        IReadOnlyList<string> ColorIdentity,
        string? ImageUrl,
        bool IsBasicLand,
        bool CanBeCommander,
        IReadOnlyDictionary<string, string> Legalities);

    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/cards").WithTags("Cartas").RequireAuthorization();

        group.MapGet("/autocomplete", AutocompleteAsync)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AutocompleteCards")
            .WithSummary("Até 20 nomes de carta para o campo de busca.")
            .WithDescription("Com menos de 2 letras devolve lista vazia sem consultar a Scryfall. Use debounce de 300 ms no cliente.");

        group.MapGet("/named", GetByNameAsync)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetCardByName")
            .WithSummary("Dados de uma carta pelo nome (exato ou o mais parecido).");

        return app;
    }

    private static async Task<Results<Ok<IReadOnlyList<string>>, ValidationProblem>> AutocompleteAsync(
        string? q, ICardCatalog catalog, CancellationToken cancellationToken)
    {
        if (q is { Length: > MaxQueryLength })
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["q"] = [$"A busca pode ter no máximo {MaxQueryLength} caracteres."] });
        }
        return TypedResults.Ok(await catalog.AutocompleteAsync(q ?? string.Empty, cancellationToken));
    }

    private static async Task<Results<Ok<CardResponse>, NotFound, ValidationProblem>> GetByNameAsync(
        string? name, ICardCatalog catalog, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxQueryLength)
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["name"] = [$"Informe o nome da carta (até {MaxQueryLength} caracteres)."] });
        }

        var card = await catalog.FindByNameAsync(name, cancellationToken);
        return card is null ? TypedResults.NotFound() : TypedResults.Ok(ToResponse(card));
    }

    public static CardResponse ToResponse(CardInfo card) => new(
        card.ScryfallId,
        card.Name,
        card.TypeLine,
        card.ManaCost,
        card.Cmc,
        card.Colors.ToSymbols(),
        card.ColorIdentity.ToSymbols(),
        card.ImageUrl,
        card.IsBasicLand,
        card.CanBeCommander,
        card.Legalities);
}
