using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using static MtgDecks.Api.Tests.Endpoints.DeckTestHelpers;

namespace MtgDecks.Api.Tests.Endpoints;

public class ArenaEndpointsTests(MySqlFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ListaArena = """
        About
        Name Izzet Tempo

        Deck
        4 Lightning Bolt (M10) 146
        4 Delver of Secrets (ISD) 51
        52 Island (M21) 266

        Sideboard
        2 Counterspell (MH2) 267
        """;

    private static Task<HttpResponseMessage> Importar(HttpClient client, string text, string format = "legacy", string? name = null) =>
        client.PostAsJsonAsync("/api/decks/import", new { name, format, isPublic = false, text }, Ct);

    [Fact]
    public async Task Importa_a_lista_do_Arena_com_o_nome_da_secao_About()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var response = await Importar(client, ListaArena);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var deck = await Ler<Deck>(response, Ct);
        Assert.Equal(("Izzet Tempo", "legacy"), (deck.Name, deck.Format));
        Assert.Equal(new Counts(60, 2, 0), deck.Counts);
        Assert.Contains(deck.Cards, c => c.Name == "Delver of Secrets // Insectile Aberration" && c.Quantity == 4);
        Assert.Equal(["U", "R"], deck.Colors);
    }

    [Fact]
    public async Task Nome_informado_vale_mais_que_o_da_lista()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var deck = await Ler<Deck>(await Importar(client, ListaArena, name: "Meu Tempo"), Ct);

        Assert.Equal("Meu Tempo", deck.Name);
    }

    [Fact]
    public async Task Linha_que_nao_entende_ou_carta_inexistente_responde_400_no_campo_text()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var malFormada = await Importar(client, "4 Lightning Bolt\nquatro Island");
        var inexistente = await Importar(client, "4 Lightning Bolt\n4 Carta Que Nao Existe");

        Assert.Equal(HttpStatusCode.BadRequest, malFormada.StatusCode);
        Assert.StartsWith("Linha 2:", (await Ler<HttpValidationProblemDetails>(malFormada, Ct)).Errors["text"].Single());
        Assert.Equal(["Carta não encontrada: Carta Que Nao Existe."], (await Ler<HttpValidationProblemDetails>(inexistente, Ct)).Errors["text"]);
    }

    [Fact]
    public async Task Lista_que_passa_do_maximo_responde_422()
    {
        var (client, _) = await ClienteLogado(db, Ct);

        var response = await Importar(client, "5 Lightning Bolt\n55 Mountain", "modern");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Sem_login_nao_importa()
    {
        var response = await Importar(db.CreateClient(), ListaArena);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Exporta_em_texto_com_so_a_frente_das_cartas_de_duas_faces()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var deck = await Ler<Deck>(await Importar(client, ListaArena), Ct);

        var response = await client.GetAsync($"/api/decks/{deck.Id}/export", Ct);

        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            "Deck\n4 Delver of Secrets\n52 Island\n4 Lightning Bolt\n\nSideboard\n2 Counterspell\n",
            await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Exportar_segue_a_visibilidade_do_deck()
    {
        var (dono, _) = await ClienteLogado(db, Ct);
        var privado = await Criar(dono, Novo("Privado", "modern", cards: Burn60), Ct);
        var publico = await Criar(dono, Novo("Público", "modern", isPublic: true, cards: Burn60), Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await db.CreateClient().GetAsync($"/api/decks/{privado.Id}/export", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await db.CreateClient().GetAsync($"/api/decks/{publico.Id}/export", Ct)).StatusCode);
    }

    [Fact]
    public async Task Exportar_e_importar_de_novo_da_o_mesmo_deck()
    {
        var (client, _) = await ClienteLogado(db, Ct);
        var original = await Criar(client, Novo("Atraxa", "commander", cards:
            [Linha("Atraxa, Praetors' Voice", 1, "commander"), Linha("Sol Ring", 1), Linha("Forest", 98)]), Ct);
        var texto = await client.GetStringAsync($"/api/decks/{original.Id}/export", Ct);

        var copia = await Ler<Deck>(await Importar(client, texto, "commander", "Cópia"), Ct);

        Assert.Equal(original.Counts, copia.Counts);
        Assert.Equal(original.Cards.Select(c => (c.Name, c.Quantity, c.Zone)), copia.Cards.Select(c => (c.Name, c.Quantity, c.Zone)));
    }
}
