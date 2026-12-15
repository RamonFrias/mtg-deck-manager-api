using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;

namespace MtgDecks.Application.Decks;

/// <summary>Valida nome, descrição e formato e resolve as cartas; comum a criar e editar.</summary>
public sealed class DeckInputValidator(DeckCardResolver resolver)
{
    public sealed record Validated(DeckDetails Details, IReadOnlyList<DeckCardData> Cards);

    /// <summary>Devolve os dados prontos ou o resultado de erro (400 ou 422).</summary>
    public async Task<(Validated? Value, DeckResult? Error)> ValidateAsync(DeckInput input, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = DeckRules.NormalizeName(input.Name);
        var description = DeckRules.NormalizeDescription(input.Description);

        if (DeckRules.ValidateName(name) is { Count: > 0 } nameErrors)
        {
            errors["name"] = [.. nameErrors];
        }
        if (DeckRules.ValidateDescription(description) is { Count: > 0 } descriptionErrors)
        {
            errors["description"] = [.. descriptionErrors];
        }
        if (input.Format is not { } format || !FormatCatalog.IsKnown(format))
        {
            errors["format"] = ["Escolha o formato do deck."];
            format = default;
        }

        var resolution = await resolver.ResolveAsync(input.Cards, cancellationToken);
        foreach (var (key, value) in resolution.Errors)
        {
            errors[key] = value;
        }
        if (errors.Count > 0)
        {
            return (null, new DeckResult.Invalid(errors));
        }

        var validation = DeckRules.Validate(format, resolution.Cards);
        if (!validation.IsValid)
        {
            return (null, new DeckResult.RulesViolated(validation));
        }

        return (new Validated(new DeckDetails(name, description, format, input.IsPublic), resolution.Cards), null);
    }
}

/// <summary>Cria um deck do usuário logado.</summary>
public sealed class CreateDeck(IDeckRepository decks, DeckInputValidator validator, DeckViewBuilder views, TimeProvider time)
{
    public async Task<DeckResult> ExecuteAsync(Guid userId, DeckInput input, CancellationToken cancellationToken)
    {
        var (value, error) = await validator.ValidateAsync(input, cancellationToken);
        if (value is null)
        {
            return error!;
        }

        var deck = Deck.Create(userId, value.Details, value.Cards, time.GetUtcNow());
        decks.Add(deck);
        await decks.SaveChangesAsync(cancellationToken);
        return new DeckResult.Success(await views.BuildAsync(deck, cancellationToken));
    }
}

/// <summary>Edita um deck. Só o dono: deck público de outra pessoa = 403; privado = 404.</summary>
public sealed class UpdateDeck(IDeckRepository decks, DeckInputValidator validator, DeckViewBuilder views, TimeProvider time)
{
    public async Task<DeckResult> ExecuteAsync(Guid userId, Guid deckId, DeckInput input, CancellationToken cancellationToken)
    {
        var deck = await decks.GetAsync(deckId, cancellationToken);
        if (DeckAccess.CheckOwner(deck, userId) is { } denied)
        {
            return denied;
        }

        var (value, error) = await validator.ValidateAsync(input, cancellationToken);
        if (value is null)
        {
            return error!;
        }

        deck!.Update(value.Details, value.Cards, time.GetUtcNow());
        try
        {
            await decks.SaveChangesAsync(cancellationToken);
        }
        catch (DeckConflictException)
        {
            return new DeckResult.Conflict();
        }
        return new DeckResult.Success(await views.BuildAsync(deck, cancellationToken));
    }
}

/// <summary>Exclui um deck. Só o dono.</summary>
public sealed class DeleteDeck(IDeckRepository decks)
{
    public async Task<DeckResult?> ExecuteAsync(Guid userId, Guid deckId, CancellationToken cancellationToken)
    {
        var deck = await decks.GetAsync(deckId, cancellationToken);
        if (DeckAccess.CheckOwner(deck, userId) is { } denied)
        {
            return denied;
        }

        decks.Remove(deck!);
        try
        {
            await decks.SaveChangesAsync(cancellationToken);
        }
        catch (DeckConflictException)
        {
            return new DeckResult.Conflict();
        }
        return null;
    }
}

/// <summary>Mostra um deck: público para qualquer um, privado só para o dono.</summary>
public sealed class GetDeck(IDeckRepository decks, DeckViewBuilder views)
{
    public async Task<DeckView?> ExecuteAsync(Guid? userId, Guid deckId, CancellationToken cancellationToken)
    {
        var deck = await decks.GetAsync(deckId, cancellationToken);
        return deck is not null && deck.IsVisibleTo(userId) ? await views.BuildAsync(deck, cancellationToken) : null;
    }
}

/// <summary>Decks do usuário logado, públicos e privados.</summary>
public sealed class ListMyDecks(IDeckRepository decks)
{
    public Task<IReadOnlyList<DeckSummary>> ExecuteAsync(Guid userId, CancellationToken cancellationToken) =>
        decks.ListByOwnerAsync(userId, cancellationToken);
}

internal static class DeckAccess
{
    /// <summary>Null quando o usuário é o dono; senão, o resultado que o endpoint deve devolver.</summary>
    public static DeckResult? CheckOwner(Deck? deck, Guid userId) => deck switch
    {
        null => new DeckResult.NotFound(),
        _ when deck.IsOwnedBy(userId) => null,
        { IsPublic: true } => new DeckResult.Forbidden(),
        _ => new DeckResult.NotFound(),
    };
}

/// <summary>Decks públicos de todos os jogadores, com filtros e paginação (ADR 0009).</summary>
public sealed class ListPublicDecks(IDeckRepository decks)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MaxFilterLength = 100;

    /// <summary>Teto da página: evita estouro no cálculo do OFFSET e varreduras gigantes no banco.</summary>
    public const int MaxPage = 10_000;

    public Task<PagedResult<DeckSummary>> ExecuteAsync(PublicDeckQuery query, CancellationToken cancellationToken) =>
        decks.ListPublicAsync(query, cancellationToken);
}
