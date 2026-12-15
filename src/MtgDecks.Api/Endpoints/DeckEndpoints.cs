using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Application.Decks;
using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;

namespace MtgDecks.Api.Endpoints;

/// <summary>Formatos e decks (ADR 0005 e 0009). Só o dono edita ou exclui; deck privado só o dono vê.</summary>
internal static class DeckEndpoints
{
    public const string RulesViolatedTitle = "O deck não respeita as regras do formato.";

    /// <summary>Corpo máximo de criar/editar: 250 linhas de cartas cabem com folga; o padrão do Kestrel (30 MB) é demais.</summary>
    public const long MaxBodyBytes = 64 * 1024;

    public sealed record FormatResponse(
        DeckFormat Format, string Name, int? MinMainDeck, int? MaxMainDeck, int? MaxSideboard, int? MaxCopies, bool Singleton, bool HasCommander);

    public sealed record DeckCardRequest(string? Name, int Quantity, DeckZone Zone = DeckZone.Main);

    public sealed record DeckRequest(
        string? Name, string? Description, DeckFormat? Format, bool IsPublic = false, IReadOnlyList<DeckCardRequest>? Cards = null)
    {
        public DeckInput ToInput() =>
            new(Name, Description, Format, IsPublic, Cards?.Select(c => new DeckCardInput(c.Name, c.Quantity, c.Zone)).ToList());
    }

    public sealed record ImportDeckRequest(string? Name, DeckFormat? Format, bool IsPublic = false, string? Text = null);

    public sealed record OwnerResponse(Guid Id, string UserName);

    public sealed record DeckCountsResponse(int Main, int Sideboard, int Commander);

    public sealed record DeckCardResponse(
        string Name, int Quantity, DeckZone Zone, Guid? ScryfallId, string? ManaCost, string? TypeLine, decimal? Cmc, string? ImageUrl);

    public sealed record DeckIssueResponse(string Code, string Message, string? CardName);

    public sealed record DeckResponse(
        Guid Id,
        string Name,
        string? Description,
        DeckFormat Format,
        bool IsPublic,
        IReadOnlyList<string> Colors,
        OwnerResponse Owner,
        bool IsOwner,
        DeckCountsResponse Counts,
        bool IsComplete,
        IReadOnlyList<DeckCardResponse> Cards,
        IReadOnlyList<DeckIssueResponse> Warnings,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    public sealed record DeckSummaryResponse(
        Guid Id,
        string Name,
        DeckFormat Format,
        bool IsPublic,
        IReadOnlyList<string> Colors,
        OwnerResponse Owner,
        DeckCountsResponse Counts,
        bool IsComplete,
        DateTimeOffset UpdatedAt);

    public static IEndpointRouteBuilder MapDeckEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/formats", () => TypedResults.Ok(FormatCatalog.All.Select(ToResponse).ToList()))
            .WithTags("Decks")
            .WithName("ListFormats")
            .WithSummary("Formatos e os limites de cada um (ADR 0005). Os clientes usam para os contadores, sem repetir os números.");

        var group = app.MapGroup("/api/decks").WithTags("Decks");

        group.MapGet("/", ListMineAsync)
            .RequireAuthorization()
            .WithName("ListMyDecks")
            .WithSummary("Decks do usuário logado, públicos e privados, mais recentes primeiro.");

        group.MapPost("/", CreateAsync)
            .RequireAuthorization()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("CreateDeck")
            .WithSummary("Cria um deck. As cartas vão pelo nome; a API completa os dados pela Scryfall.")
            .WithDescription("Passar de um máximo do formato responde 422 com ruleErrors e warnings. Ficar abaixo do mínimo e o que depende da Scryfall voltam em warnings, e o deck salva.");

        group.MapPost("/import", ImportAsync)
            .RequireAuthorization()
            .WithMetadata(new RequestSizeLimitAttribute(2 * MaxBodyBytes)) // 20 000 caracteres de texto, com folga para UTF-8
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("ImportDeck")
            .WithSummary("Cria um deck a partir de uma lista no formato do MTG Arena.")
            .WithDescription("Seções Commander, Deck e Sideboard (ou linha em branco antes do sideboard). Coleção e número da impressão são ignorados. Sem nome, usa o \"Name\" da seção About ou \"Deck importado\".");

        group.MapGet("/{id:guid}/export", ExportAsync)
            .Produces<string>(StatusCodes.Status200OK, "text/plain")
            .WithName("ExportDeck")
            .WithSummary("Lista do deck no formato do MTG Arena, em texto. Mesma visibilidade do GET do deck.");

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetDeck")
            .WithSummary("Mostra um deck. Público para qualquer um; privado só para o dono (para os outros, 404).");

        group.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes))
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("UpdateDeck")
            .WithSummary("Substitui os dados e as cartas do deck. Só o dono.");

        group.MapDelete("/{id:guid}", DeleteAsync)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithName("DeleteDeck")
            .WithSummary("Exclui o deck. Só o dono.");

        return app;
    }

    private static async Task<Ok<List<DeckSummaryResponse>>> ListMineAsync(
        ClaimsPrincipal user, ListMyDecks useCase, CancellationToken cancellationToken)
    {
        var decks = await useCase.ExecuteAsync(RequiredUserId(user), cancellationToken);
        return TypedResults.Ok(decks.Select(ToResponse).ToList());
    }

    private static async Task<Results<Created<DeckResponse>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        DeckRequest request, ClaimsPrincipal user, CreateDeck useCase, CancellationToken cancellationToken)
    {
        var userId = RequiredUserId(user);
        return await useCase.ExecuteAsync(userId, request.ToInput(), cancellationToken) switch
        {
            DeckResult.Success s => TypedResults.Created($"/api/decks/{s.View.Deck.Id}", ToResponse(s.View, userId)),
            DeckResult.Invalid invalid => ToValidationProblem(invalid),
            var other => ToProblem(other),
        };
    }

    private static async Task<Results<Created<DeckResponse>, ValidationProblem, ProblemHttpResult>> ImportAsync(
        ImportDeckRequest request, ClaimsPrincipal user, ImportDeck useCase, CancellationToken cancellationToken)
    {
        var userId = RequiredUserId(user);
        var input = new ImportDeckInput(request.Name, request.Format, request.IsPublic, request.Text);
        return await useCase.ExecuteAsync(userId, input, cancellationToken) switch
        {
            DeckResult.Success s => TypedResults.Created($"/api/decks/{s.View.Deck.Id}", ToResponse(s.View, userId)),
            DeckResult.Invalid invalid => ToValidationProblem(invalid),
            var other => ToProblem(other),
        };
    }

    private static async Task<Results<ContentHttpResult, NotFound>> ExportAsync(
        Guid id, ClaimsPrincipal user, ExportDeck useCase, CancellationToken cancellationToken)
    {
        var export = await useCase.ExecuteAsync(UserId(user), id, cancellationToken);
        return export is { } e ? TypedResults.Text(e.Text, "text/plain; charset=utf-8") : TypedResults.NotFound();
    }

    private static async Task<Results<Ok<DeckResponse>, NotFound>> GetAsync(
        Guid id, ClaimsPrincipal user, GetDeck useCase, CancellationToken cancellationToken)
    {
        var userId = UserId(user);
        var view = await useCase.ExecuteAsync(userId, id, cancellationToken);
        return view is null ? TypedResults.NotFound() : TypedResults.Ok(ToResponse(view, userId));
    }

    private static async Task<Results<Ok<DeckResponse>, ValidationProblem, ProblemHttpResult>> UpdateAsync(
        Guid id, DeckRequest request, ClaimsPrincipal user, UpdateDeck useCase, CancellationToken cancellationToken)
    {
        var userId = RequiredUserId(user);
        return await useCase.ExecuteAsync(userId, id, request.ToInput(), cancellationToken) switch
        {
            DeckResult.Success s => TypedResults.Ok(ToResponse(s.View, userId)),
            DeckResult.Invalid invalid => ToValidationProblem(invalid),
            var other => ToProblem(other),
        };
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, DeleteDeck useCase, CancellationToken cancellationToken)
    {
        var result = await useCase.ExecuteAsync(RequiredUserId(user), id, cancellationToken);
        return result switch
        {
            null => TypedResults.NoContent(),
            DeckResult.Invalid invalid => ToValidationProblem(invalid),
            _ => ToProblem(result),
        };
    }

    /// <summary>Entrada inválida: 400 com o campo de cada erro.</summary>
    public static ValidationProblem ToValidationProblem(DeckResult.Invalid invalid) =>
        TypedResults.ValidationProblem(invalid.Errors.ToDictionary(e => e.Key, e => e.Value), title: "Dados do deck inválidos.");

    /// <summary>Os outros erros dos casos de uso em HTTP (skill novo-endpoint): 422, 403 ou 404.</summary>
    public static ProblemHttpResult ToProblem(DeckResult result) => result switch
    {
        DeckResult.RulesViolated violated => TypedResults.Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity,
            title: RulesViolatedTitle,
            detail: string.Join(" ", violated.Validation.Errors.Select(e => e.Message)),
            extensions: new Dictionary<string, object?>
            {
                ["ruleErrors"] = violated.Validation.Errors.Select(ToResponse).ToList(),
                ["warnings"] = violated.Validation.Warnings.Select(ToResponse).ToList(),
            }),
        DeckResult.Forbidden => TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden, title: "Só o dono pode alterar este deck."),
        DeckResult.Conflict => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict, title: "O deck foi alterado em outro lugar. Recarregue e tente de novo."),
        _ => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Deck não encontrado."),
    };

    public static Guid? UserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static Guid RequiredUserId(ClaimsPrincipal user) =>
        UserId(user) ?? throw new InvalidOperationException("Rota protegida sem usuário logado.");

    private static FormatResponse ToResponse(FormatRules rules) => new(
        rules.Format, rules.DisplayName, rules.MinMainDeck, rules.MaxMainDeck, rules.MaxSideboard, rules.MaxCopies, rules.Singleton, rules.HasCommander);

    private static DeckIssueResponse ToResponse(DeckIssue issue) => new(issue.Code, issue.Message, issue.CardName);

    public static DeckSummaryResponse ToResponse(DeckSummary deck) => new(
        deck.Id,
        deck.Name,
        deck.Format,
        deck.IsPublic,
        deck.Colors.ToSymbols(),
        new OwnerResponse(deck.OwnerId, deck.OwnerUserName),
        new DeckCountsResponse(deck.MainCount, deck.SideboardCount, deck.CommanderCount),
        deck.IsComplete,
        deck.UpdatedAt);

    public static DeckResponse ToResponse(DeckView view, Guid? userId)
    {
        var deck = view.Deck;
        var cards = deck.Cards
            .OrderBy(c => c.Zone switch { DeckZone.Commander => 0, DeckZone.Main => 1, _ => 2 })
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var data = c.ScryfallId is { } sid && view.CardData.TryGetValue(sid, out var info) ? info : null;
                return new DeckCardResponse(c.Name, c.Quantity, c.Zone, c.ScryfallId, data?.ManaCost, data?.TypeLine, data?.Cmc, data?.ImageUrl);
            })
            .ToList();

        return new DeckResponse(
            deck.Id,
            deck.Name,
            deck.Description,
            deck.Format,
            deck.IsPublic,
            deck.Colors.ToSymbols(),
            new OwnerResponse(deck.OwnerId, view.OwnerUserName),
            userId is { } id && deck.IsOwnedBy(id),
            new DeckCountsResponse(deck.MainCount, deck.SideboardCount, deck.CommanderCount),
            deck.IsComplete,
            cards,
            view.Warnings.Select(ToResponse).ToList(),
            deck.CreatedAt,
            deck.UpdatedAt);
    }
}
