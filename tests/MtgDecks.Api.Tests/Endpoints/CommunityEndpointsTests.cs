using System.Net;
using System.Net.Http.Json;
using static MtgDecks.Api.Tests.Endpoints.DeckTestHelpers;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>O banco é compartilhado: cada teste cria um dono novo e filtra por ele, para enxergar só os próprios decks.</summary>
public class CommunityEndpointsTests(MySqlFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<PageOf> Listar(string query) =>
        (await db.CreateClient().GetFromJsonAsync<PageOf>($"/api/community/decks?{query}", Json, Ct))!;

    [Fact]
    public async Task Lista_so_os_publicos_mais_recentes_primeiro_sem_login()
    {
        var (client, dono) = await ClienteLogado(db, Ct);
        await Criar(client, Novo("Primeiro", "modern", isPublic: true, cards: Burn60), Ct);
        await Criar(client, Novo("Privado", "modern", isPublic: false, cards: Burn60), Ct);
        await Criar(client, Novo("Segundo", "casual", isPublic: true), Ct);

        var pagina = await Listar($"owner={dono}");

        Assert.Equal(["Segundo", "Primeiro"], pagina.Items.Select(d => d.Name));
        Assert.Equal((1, 20, 2), (pagina.Page, pagina.PageSize, pagina.TotalCount));
        Assert.All(pagina.Items, d => Assert.Equal(dono, d.Owner.UserName));
    }

    [Fact]
    public async Task Filtra_por_formato_e_por_nome_do_deck()
    {
        var (client, dono) = await ClienteLogado(db, Ct);
        await Criar(client, Novo("Burn de Modern", "modern", isPublic: true, cards: Burn60), Ct);
        await Criar(client, Novo("Burn de Legacy", "legacy", isPublic: true, cards: Burn60), Ct);
        await Criar(client, Novo("Controle", "legacy", isPublic: true), Ct);

        Assert.Equal(["Burn de Legacy", "Controle"], (await Listar($"owner={dono}&format=legacy")).Items.Select(d => d.Name).Order());
        Assert.Equal(["Burn de Legacy", "Burn de Modern"], (await Listar($"owner={dono}&q=burn")).Items.Select(d => d.Name).Order());
    }

    [Fact]
    public async Task Filtra_por_cores_que_o_deck_precisa_ter_ou_so_incolores()
    {
        var (client, dono) = await ClienteLogado(db, Ct);
        await Criar(client, Novo("Vermelho", "casual", isPublic: true, cards: [Linha("Lightning Bolt", 1)]), Ct);
        await Criar(client, Novo("Izzet", "casual", isPublic: true, cards: [Linha("Lightning Bolt", 1), Linha("Counterspell", 1)]), Ct);
        await Criar(client, Novo("Artefatos", "casual", isPublic: true, cards: [Linha("Sol Ring", 1)]), Ct);

        Assert.Equal(["Izzet", "Vermelho"], (await Listar($"owner={dono}&colors=R")).Items.Select(d => d.Name).Order());
        Assert.Equal(["Izzet"], (await Listar($"owner={dono}&colors=ur")).Items.Select(d => d.Name));
        Assert.Equal(["Artefatos"], (await Listar($"owner={dono}&colors=C")).Items.Select(d => d.Name));
    }

    [Fact]
    public async Task Curingas_do_LIKE_na_busca_sao_texto()
    {
        var (client, dono) = await ClienteLogado(db, Ct);
        await Criar(client, Novo("100% burn", "casual", isPublic: true), Ct);
        await Criar(client, Novo("1000 burn", "casual", isPublic: true), Ct);

        Assert.Equal(["100% burn"], (await Listar($"owner={dono}&q={Uri.EscapeDataString("0%")}")).Items.Select(d => d.Name));
        Assert.Empty((await Listar($"owner={dono}&q=_")).Items);
    }

    [Fact]
    public async Task Pagina_os_resultados()
    {
        var (client, dono) = await ClienteLogado(db, Ct);
        for (var i = 1; i <= 5; i++)
        {
            await Criar(client, Novo($"Deck {i}", "casual", isPublic: true), Ct);
        }

        var segunda = await Listar($"owner={dono}&page=2&pageSize=2");

        Assert.Equal(["Deck 3", "Deck 2"], segunda.Items.Select(d => d.Name));
        Assert.Equal((2, 2, 5), (segunda.Page, segunda.PageSize, segunda.TotalCount));
        Assert.Single((await Listar($"owner={dono}&page=3&pageSize=2")).Items);
    }

    [Theory]
    [InlineData("format=brawl", "format")]
    [InlineData("format=7", "format")]
    [InlineData("colors=RX", "colors")]
    [InlineData("page=0", "page")]
    [InlineData("page=2147483647&pageSize=50", "page")]
    [InlineData("pageSize=51", "pageSize")]
    public async Task Filtro_invalido_responde_400(string query, string campo)
    {
        var response = await db.CreateClient().GetAsync($"/api/community/decks?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(campo, (await Ler<Microsoft.AspNetCore.Http.HttpValidationProblemDetails>(response, Ct)).Errors.Keys);
    }
}
