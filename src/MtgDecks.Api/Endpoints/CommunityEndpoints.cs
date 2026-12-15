using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Application.Decks;
using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;
using static MtgDecks.Api.Endpoints.DeckEndpoints;

namespace MtgDecks.Api.Endpoints;

/// <summary>Comunidade: decks públicos de todos os jogadores, sem precisar de login (ADR 0009).</summary>
internal static class CommunityEndpoints
{
    public sealed record PageResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

    public static IEndpointRouteBuilder MapCommunityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/community/decks", ListAsync)
            .WithTags("Comunidade")
            .WithName("ListPublicDecks")
            .WithSummary("Decks públicos, mais recentes primeiro, com filtros e paginação.")
            .WithDescription("format: um formato (ex.: commander). colors: símbolos WUBRG que o deck precisa ter (ex.: UR), ou C para só incolores. " +
                "q: parte do nome do deck. owner: parte do nome do dono. page começa em 1; pageSize vai de 1 a 50 (padrão 20).");
        return app;
    }

    private static async Task<Results<Ok<PageResponse<DeckSummaryResponse>>, ValidationProblem>> ListAsync(
        ListPublicDecks useCase,
        CancellationToken cancellationToken,
        string? format = null,
        string? colors = null,
        string? q = null,
        string? owner = null,
        int page = 1,
        int pageSize = ListPublicDecks.DefaultPageSize)
    {
        var errors = new Dictionary<string, string[]>();

        DeckFormat? parsedFormat = null;
        if (!string.IsNullOrWhiteSpace(format))
        {
            if (Enum.TryParse<DeckFormat>(format, ignoreCase: true, out var f) && FormatCatalog.IsKnown(f) && !int.TryParse(format, out _))
            {
                parsedFormat = f;
            }
            else
            {
                errors["format"] = ["Formato desconhecido."];
            }
        }

        var colorless = false;
        var colorMask = DeckColors.Colorless;
        if (!string.IsNullOrWhiteSpace(colors))
        {
            var symbols = colors.Trim().ToUpperInvariant();
            if (symbols == "C")
            {
                colorless = true;
            }
            else if (symbols.All(c => "WUBRG".Contains(c)))
            {
                colorMask = DeckColorSymbols.FromSymbols(symbols.Select(c => c.ToString()));
            }
            else
            {
                errors["colors"] = ["Use os símbolos W, U, B, R e G (ex.: UR), ou C para incolor."];
            }
        }

        if (q is { Length: > ListPublicDecks.MaxFilterLength })
        {
            errors["q"] = [$"A busca pode ter no máximo {ListPublicDecks.MaxFilterLength} caracteres."];
        }
        if (owner is { Length: > ListPublicDecks.MaxFilterLength })
        {
            errors["owner"] = [$"A busca pode ter no máximo {ListPublicDecks.MaxFilterLength} caracteres."];
        }
        if (page is < 1 or > ListPublicDecks.MaxPage)
        {
            errors["page"] = [$"A página vai de 1 a {ListPublicDecks.MaxPage}."];
        }
        if (pageSize is < 1 or > ListPublicDecks.MaxPageSize)
        {
            errors["pageSize"] = [$"O tamanho da página vai de 1 a {ListPublicDecks.MaxPageSize}."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors, title: "Filtros inválidos.");
        }

        var result = await useCase.ExecuteAsync(
            new PublicDeckQuery(parsedFormat, colorMask, colorless, q, owner, page, pageSize), cancellationToken);
        return TypedResults.Ok(new PageResponse<DeckSummaryResponse>(
            result.Items.Select(ToResponse).ToList(), result.Page, result.PageSize, result.TotalCount));
    }
}
