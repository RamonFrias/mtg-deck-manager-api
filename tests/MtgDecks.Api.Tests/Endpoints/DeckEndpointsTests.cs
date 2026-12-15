using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MtgDecks.Application.Decks;
using DeckDetails = MtgDecks.Domain.Decks.DeckDetails;
using MtgDecks.Domain.Formats;
using static MtgDecks.Api.Tests.Endpoints.DeckTestHelpers;

namespace MtgDecks.Api.Tests.Endpoints;

public class DeckEndpointsTests(MySqlFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Format(string format, string Name, int? MinMainDeck, int? MaxMainDeck, int? MaxSideboard, int? MaxCopies, bool Singleton, bool HasCommander);

    // ---------- formatos ----------

    [Fact]
    public async Task Formatos_sao_publicos_e_vem_com_os_limites()
    {
        var formatos = await db.CreateClient().GetFromJsonAsync<Format[]>("/api/formats", Json, Ct);

        Assert.Equal(9, formatos!.Length);
        var commander = Assert.Single(formatos, f => f.format == "commander");
        Assert.Equal((100, 100, 0, 1, true, true), (commander.MinMainDeck!.Value, commander.MaxMainDeck!.Value, commander.MaxSideboard!.Value, commander.MaxCopies!.Value, commander.Singleton, commander.HasCommander));
        Assert.Contains(formatos, f => f.format == "limited");
    }

    // ---------- criar ----------

    [Fact]
    public async Task Criar_completa_as_cartas_pela_Scryfall_e_calcula_cores()
    {
        var (client, nome) = await ClienteLogado(db, Ct);

        var response = await client.PostAsJsonAsync("/api/decks",
            Novo("  Burn  ", "modern", description: "Rápido", cards: [Linha("lightning bolt", 4), Linha("Mountain", 56), Linha("Counterspell", 2, "sideboard")]), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var deck = await Ler<Deck>(response, Ct);
        Assert.Equal($"/api/decks/{deck.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal(("Burn", "Rápido", "modern", false), (deck.Name, deck.Description, deck.Format, deck.IsPublic));
        Assert.Equal(["R"], deck.Colors);
        Assert.Equal(new Counts(60, 2, 0), deck.Counts);
        Assert.True(deck.IsComplete);
        Assert.True(deck.IsOwner);
        Assert.Equal(nome, deck.Owner.UserName);
        var bolt = Assert.Single(deck.Cards, c => c.Name == "Lightning Bolt");
        Assert.Equal(FakeCardCatalog.Get("Lightning Bolt").ScryfallId, bolt.ScryfallId);
        Assert.Equal("{R}", bolt.ManaCost);
        Assert.NotNull(bolt.ImageUrl);
        var aviso = Assert.Single(deck.Warnings); // Counterspell não é legal no Modern
        Assert.Equal(("not_legal", "Counterspell"), (aviso.Code, aviso.CardName));
    }

    [Fact]
    public async Task Sem_login_nao_cria_deck()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/decks", Novo("Burn", "modern", cards: Burn60), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Entrada_invalida_responde_400_com_o_campo_de_cada_erro()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var response = await client.PostAsJsonAsync("/api/decks",
            new { name = " ", cards = new[] { Linha("Carta Que Nao Existe", 1), Linha("Mountain", 0) } }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = await Ler<HttpValidationProblemDetails>(response, Ct);
        Assert.Equal(["cards[1].quantity", "format", "name"], erros.Errors.Keys.Order());

        var naoExiste = await client.PostAsJsonAsync("/api/decks", Novo("X", "casual", cards: [Linha("Mountain", 1), Linha("Carta Que Nao Existe", 1)]), Ct);
        var erro = (await Ler<HttpValidationProblemDetails>(naoExiste, Ct)).Errors["cards[1].name"];
        Assert.Equal(["Carta não encontrada: Carta Que Nao Existe."], erro);
    }

    [Fact]
    public async Task Formato_desconhecido_responde_400()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var response = await client.PostAsJsonAsync("/api/decks", new { name = "X", format = "brawl" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Passar_de_um_maximo_responde_422_com_os_erros_e_os_avisos()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var response = await client.PostAsJsonAsync("/api/decks", Novo("Burn", "modern", cards: [Linha("Lightning Bolt", 5), Linha("Mountain", 20)]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problema = await Ler<RulesProblem>(response, Ct);
        Assert.Equal("O deck não respeita as regras do formato.", problema.Title);
        Assert.Equal(("too_many_copies", "Lightning Bolt"), (problema.RuleErrors.Single().Code, problema.RuleErrors.Single().CardName));
        Assert.Equal("below_min", problema.Warnings.Single().Code);
    }

    [Fact]
    public async Task Deck_incompleto_salva_com_aviso_e_linhas_repetidas_sao_somadas()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var deck = await Criar(client, Novo("Montanhas", "standard", cards: [Linha("Mountain", 10), Linha("mountain", 10)]), Ct);

        Assert.False(deck.IsComplete);
        Assert.Equal("below_min", Assert.Single(deck.Warnings).Code);
        Assert.Equal(20, Assert.Single(deck.Cards).Quantity);
    }

    [Fact]
    public async Task Commander_usa_a_cor_do_comandante_e_avisa_fora_da_identidade()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var deck = await Criar(client, Novo("Atraxa", "commander", cards:
        [
            Linha("Atraxa, Praetors' Voice", 1, "commander"),
            Linha("Sol Ring", 1),
            Linha("Lightning Bolt", 1),
            Linha("Forest", 97),
        ]), Ct);

        Assert.Equal(["W", "U", "B", "G"], deck.Colors);
        Assert.Equal(new Counts(99, 0, 1), deck.Counts);
        Assert.True(deck.IsComplete);
        Assert.Equal("Atraxa, Praetors' Voice", deck.Cards[0].Name); // o comandante vem primeiro
        Assert.Equal(("outside_color_identity", "Lightning Bolt"), (Assert.Single(deck.Warnings).Code, deck.Warnings[0].CardName));
    }

    [Fact]
    public async Task Scryfall_fora_do_ar_salva_com_basicos_pelo_nome_e_cartas_nao_conferidas()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var desconhecida = $"Carta {FakeCardCatalog.FailureMarker}";

        var deck = await Criar(client, Novo("Offline", "casual", cards: [Linha("Mountain", 30), Linha(desconhecida, 1)]), Ct);

        Assert.Equal(2, deck.Cards.Length);
        Assert.Null(Assert.Single(deck.Cards, c => c.Name == desconhecida).ScryfallId);
        Assert.Equal(("card_unverified", desconhecida), (Assert.Single(deck.Warnings).Code, deck.Warnings[0].CardName));
    }

    // ---------- ver ----------

    [Fact]
    public async Task Deck_privado_so_o_dono_ve_e_publico_qualquer_um_ve()
    {
        var (dono, _) = await ClienteLogado(db, Ct);
        var (outro, _) = await ClienteLogado(db, Ct);
        var privado = await Criar(dono, Novo("Privado", "modern", isPublic: false, cards: Burn60), Ct);
        var publico = await Criar(dono, Novo("Público", "modern", isPublic: true, cards: Burn60), Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await outro.GetAsync($"/api/decks/{privado.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await db.CreateClient().GetAsync($"/api/decks/{privado.Id}", Ct)).StatusCode);
        Assert.True((await dono.GetFromJsonAsync<Deck>($"/api/decks/{privado.Id}", Json, Ct))!.IsOwner);

        var visto = await db.CreateClient().GetFromJsonAsync<Deck>($"/api/decks/{publico.Id}", Json, Ct);
        Assert.Equal("Público", visto!.Name);
        Assert.False(visto.IsOwner);
    }

    [Fact]
    public async Task Meus_decks_lista_so_os_do_usuario_incluindo_privados()
    {
        var (client, nome) = await ClienteLogado(db, Ct);
        var (outro, _) = await ClienteLogado(db, Ct);
        await Criar(client, Novo("Primeiro", "modern", cards: Burn60), Ct);
        await Criar(client, Novo("Segundo", "casual", isPublic: true), Ct);
        await Criar(outro, Novo("De outro", "casual", isPublic: true), Ct);

        var decks = (await client.GetFromJsonAsync<Summary[]>("/api/decks", Json, Ct))!;

        Assert.Equal(["Segundo", "Primeiro"], decks.Select(d => d.Name));
        Assert.All(decks, d => Assert.Equal(nome, d.Owner.UserName));
        Assert.Equal(["R"], decks[1].Colors);
        Assert.Equal((new Counts(60, 0, 0), true), (decks[1].Counts, decks[1].IsComplete));
    }

    // ---------- editar e excluir ----------

    [Fact]
    public async Task Dono_edita_o_deck_inteiro()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var deck = await Criar(client, Novo("Burn", "modern", cards: Burn60), Ct);

        var response = await client.PutAsJsonAsync($"/api/decks/{deck.Id}",
            Novo("Mono U", "legacy", isPublic: true, cards: [Linha("Counterspell", 4), Linha("Island", 56)]), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var editado = await Ler<Deck>(response, Ct);
        Assert.Equal(("Mono U", "legacy", true), (editado.Name, editado.Format, editado.IsPublic));
        Assert.Equal(["U"], editado.Colors);
        Assert.Equal(["Counterspell", "Island"], editado.Cards.Select(c => c.Name));
        Assert.True(editado.UpdatedAt >= deck.UpdatedAt);
    }

    [Fact]
    public async Task Edicao_que_passa_do_maximo_responde_422_e_nao_altera()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var deck = await Criar(client, Novo("Burn", "modern", cards: Burn60), Ct);

        var response = await client.PutAsJsonAsync($"/api/decks/{deck.Id}", Novo("Burn", "modern", cards: [Linha("Lightning Bolt", 8)]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var atual = await client.GetFromJsonAsync<Deck>($"/api/decks/{deck.Id}", Json, Ct);
        Assert.Equal(60, atual!.Counts.Main);
    }

    [Fact]
    public async Task Outro_usuario_nao_edita_nem_exclui()
    {
        var (dono, _) = await ClienteLogado(db, Ct);
        var (outro, _) = await ClienteLogado(db, Ct);
        var publico = await Criar(dono, Novo("Público", "modern", isPublic: true, cards: Burn60), Ct);
        var privado = await Criar(dono, Novo("Privado", "modern", cards: Burn60), Ct);
        var edicao = Novo("Roubado", "casual");

        Assert.Equal(HttpStatusCode.Forbidden, (await outro.PutAsJsonAsync($"/api/decks/{publico.Id}", edicao, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outro.PutAsJsonAsync($"/api/decks/{privado.Id}", edicao, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outro.DeleteAsync($"/api/decks/{publico.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outro.DeleteAsync($"/api/decks/{privado.Id}", Ct)).StatusCode);
        Assert.Equal("Público", (await dono.GetFromJsonAsync<Deck>($"/api/decks/{publico.Id}", Json, Ct))!.Name);
    }

    [Fact]
    public async Task Cartas_que_so_diferem_no_acento_sao_linhas_diferentes()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        // Nomes desconhecidos com a Scryfall "fora do ar": ficam como digitados, e o índice único usa a collation da coluna.
        var comAcento = $"Lim-Dûl {FakeCardCatalog.FailureMarker}";
        var semAcento = $"Lim-Dul {FakeCardCatalog.FailureMarker}";

        var deck = await Criar(client, Novo("Acentos", "casual", cards: [Linha(comAcento, 1), Linha(semAcento, 1)]), Ct);

        Assert.Equal(2, deck.Cards.Length);
    }

    [Fact]
    public async Task Duas_gravacoes_do_mesmo_deck_ao_mesmo_tempo_dao_conflito()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var criado = await Criar(client, Novo("Burn", "modern", cards: Burn60), Ct);
        await using var primeira = db.Factory.Services.CreateAsyncScope();
        await using var segunda = db.Factory.Services.CreateAsyncScope();
        var repoA = primeira.ServiceProvider.GetRequiredService<IDeckRepository>();
        var repoB = segunda.ServiceProvider.GetRequiredService<IDeckRepository>();
        var deckA = (await repoA.GetAsync(criado.Id, Ct))!;
        var deckB = (await repoB.GetAsync(criado.Id, Ct))!;
        var detalhes = new DeckDetails("Burn", null, DeckFormat.Casual, false);

        deckA.Update(detalhes, [deckA.ToCardData()[0]], DateTimeOffset.UtcNow);
        await repoA.SaveChangesAsync(Ct);
        deckB.Update(detalhes with { Name = "Outro" }, [deckB.ToCardData()[0]], DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<DeckConflictException>(() => repoB.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Dono_exclui_o_deck()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var deck = await Criar(client, Novo("Burn", "modern", cards: Burn60), Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/decks/{deck.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/decks/{deck.Id}", Ct)).StatusCode);
    }
}
