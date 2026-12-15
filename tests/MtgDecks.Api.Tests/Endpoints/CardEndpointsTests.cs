using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace MtgDecks.Api.Tests.Endpoints;

public class CardEndpointsTests(MySqlFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record CardResponse(Guid ScryfallId, string Name, string TypeLine, string? ManaCost, string[] Colors, string[] ColorIdentity, bool IsBasicLand, bool CanBeCommander);

    private async Task<HttpClient> ClienteLogado()
    {
        var client = db.CreateClient();
        var nome = $"cartas-{Guid.NewGuid():N}"[..20];
        var response = await client.PostAsJsonAsync("/api/auth/register", new { userName = nome, email = $"{nome}@exemplo.com", password = "Senha#123" }, Ct);
        response.EnsureSuccessStatusCode();
        return client;
    }

    [Fact]
    public async Task Passar_do_limite_por_usuario_responde_429()
    {
        var factory = db.Factory.WithWebHostBuilder(b => b.UseSetting("RateLimiting:CardsPermitLimit", "3"));
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var nome = $"limite-{Guid.NewGuid():N}"[..20];
        (await client.PostAsJsonAsync("/api/auth/register", new { userName = nome, email = $"{nome}@exemplo.com", password = "Senha#123" }, Ct)).EnsureSuccessStatusCode();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/cards/autocomplete?q=bolt{i}", Ct)).StatusCode);
        }
        var bloqueada = await client.GetAsync("/api/cards/autocomplete?q=bolt", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, bloqueada.StatusCode);
    }

    [Fact]
    public async Task Sem_login_responde_401()
    {
        var response = await db.CreateClient().GetAsync("/api/cards/autocomplete?q=bolt", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Autocomplete_devolve_os_nomes()
    {
        var client = await ClienteLogado();

        var nomes = await client.GetFromJsonAsync<string[]>("/api/cards/autocomplete?q=forest", Ct);

        Assert.Equal(["Forest", "Snow-Covered Forest"], nomes!);
    }

    [Fact]
    public async Task Autocomplete_com_busca_longa_demais_responde_400()
    {
        var client = await ClienteLogado();

        var response = await client.GetAsync($"/api/cards/autocomplete?q={new string('a', 151)}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Carta_por_nome_devolve_os_dados_com_cores_em_simbolos()
    {
        var client = await ClienteLogado();

        var card = await client.GetFromJsonAsync<CardResponse>("/api/cards/named?name=atraxa, praetors' voice", Ct);

        Assert.NotNull(card);
        Assert.Equal("Atraxa, Praetors' Voice", card.Name);
        Assert.Equal(["W", "U", "B", "G"], card.ColorIdentity);
        Assert.True(card.CanBeCommander);
    }

    [Fact]
    public async Task Carta_inexistente_responde_404()
    {
        var client = await ClienteLogado();

        var response = await client.GetAsync("/api/cards/named?name=Carta Que Nao Existe", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Scryfall_fora_do_ar_responde_503_com_ProblemDetails()
    {
        var client = await ClienteLogado();

        var response = await client.GetAsync($"/api/cards/autocomplete?q={FakeCardCatalog.FailureMarker}", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("30", response.Headers.GetValues("Retry-After").Single());
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal("Dados de cartas indisponíveis.", problem?.Title);
    }
}
