using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MtgDecks.Application.Cards;
using MtgDecks.Domain.Decks;
using MtgDecks.Infrastructure;
using MtgDecks.Infrastructure.Scryfall;

namespace MtgDecks.Api.Tests.Scryfall;

public class ScryfallCardCatalogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Catálogo sem a resiliência nem o limite de taxa: testa só o mapeamento, o cache e os erros.</summary>
    private static (ScryfallCardCatalog Catalog, FakeScryfallHandler Handler) Criar(Func<HttpRequestMessage, string?, HttpResponseMessage> respond)
    {
        var handler = new FakeScryfallHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.scryfall.com/") };
        return (new ScryfallCardCatalog(http, new ScryfallCache(), NullLogger<ScryfallCardCatalog>.Instance), handler);
    }

    [Fact]
    public async Task Autocomplete_com_menos_de_2_letras_nao_chama_a_Scryfall()
    {
        var (catalog, handler) = Criar((_, _) => throw new InvalidOperationException("não devia chamar"));

        Assert.Empty(await catalog.AutocompleteAsync(" l ", Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Autocomplete_devolve_os_nomes_e_usa_o_cache_na_segunda_vez()
    {
        var (catalog, handler) = Criar((_, _) => FakeScryfallHandler.Fixture("autocomplete.json"));

        var primeira = await catalog.AutocompleteAsync("Light", Ct);
        var segunda = await catalog.AutocompleteAsync("light", Ct);

        Assert.Equal(["Lightning Bolt", "Lightning Helix", "Lightning Greaves"], primeira);
        Assert.Equal(primeira, segunda);
        var request = Assert.Single(handler.Requests).Request;
        Assert.Equal("/cards/autocomplete?q=Light", request.RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task Carta_por_nome_converte_os_campos_usados_pelo_projeto()
    {
        var (catalog, _) = Criar((_, _) => FakeScryfallHandler.Fixture("lightning-bolt.json"));

        var card = await catalog.FindByNameAsync("lightning bolt", Ct);

        Assert.NotNull(card);
        Assert.Equal(Guid.Parse("e3285e6b-3e79-4d7c-bf96-d920f973b80d"), card.ScryfallId);
        Assert.Equal("Lightning Bolt", card.Name);
        Assert.Equal("{R}", card.ManaCost);
        Assert.Equal(1m, card.Cmc);
        Assert.Equal(DeckColors.Red, card.Colors);
        Assert.Equal("legal", card.LegalityIn("pauper"));
        Assert.Equal("not_legal", card.LegalityIn("standard"));
        Assert.Equal("not_legal", card.LegalityIn("formato-que-nao-existe"));
        Assert.EndsWith("e3285e6b.jpg", card.ImageUrl);
        Assert.False(card.IsBasicLand);
    }

    [Fact]
    public async Task Carta_de_duas_faces_pega_cor_custo_imagem_e_texto_das_faces()
    {
        var (catalog, _) = Criar((_, _) => FakeScryfallHandler.Fixture("delver-of-secrets.json"));

        var card = await catalog.FindByNameAsync("Delver of Secrets", Ct);

        Assert.NotNull(card);
        Assert.Equal("Delver of Secrets // Insectile Aberration", card.Name);
        Assert.Equal("{U}", card.ManaCost);
        Assert.Equal(DeckColors.Blue, card.Colors);
        Assert.Equal(DeckColors.Blue, card.ColorIdentity);
        Assert.Contains("/front/", card.ImageUrl);
        Assert.Contains("Flying", card.OracleText);
        Assert.Equal("transform", card.Layout);
    }

    [Fact]
    public async Task Nome_exato_nao_encontrado_tenta_o_aproximado()
    {
        var (catalog, handler) = Criar((request, _) => request.RequestUri!.Query.StartsWith("?exact=", StringComparison.Ordinal)
            ? FakeScryfallHandler.Fixture("not-found.json", HttpStatusCode.NotFound)
            : FakeScryfallHandler.Fixture("lightning-bolt.json"));

        var card = await catalog.FindByNameAsync("lightnin bolt", Ct);

        Assert.Equal("Lightning Bolt", card?.Name);
        Assert.Equal(["?exact=lightnin%20bolt", "?fuzzy=lightnin%20bolt"], handler.Requests.Select(r => r.Request.RequestUri!.Query));
    }

    [Fact]
    public async Task Carta_inexistente_devolve_null_e_guarda_no_cache()
    {
        var (catalog, handler) = Criar((_, _) => FakeScryfallHandler.Fixture("not-found.json", HttpStatusCode.NotFound));

        Assert.Null(await catalog.FindByNameAsync("Carta Que Não Existe", Ct));
        Assert.Null(await catalog.FindByNameAsync("carta que não existe", Ct));
        Assert.Equal(2, handler.Requests.Count); // exact + fuzzy só na primeira vez
    }

    [Fact]
    public async Task Varias_cartas_vao_em_lotes_de_75_e_listam_as_nao_encontradas()
    {
        var bolt = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scryfall", "lightning-bolt.json"));
        var delver = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scryfall", "delver-of-secrets.json"));
        var (catalog, handler) = Criar((request, body) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return FakeScryfallHandler.Fixture("not-found.json", HttpStatusCode.NotFound);
            }
            var nomes = JsonDocument.Parse(body!).RootElement.GetProperty("identifiers").EnumerateArray()
                .Select(i => i.GetProperty("name").GetString()!).ToList();
            var data = new List<string>();
            if (nomes.Contains("Lightning Bolt"))
            {
                data.Add(bolt);
            }
            if (nomes.Contains("Delver of Secrets"))
            {
                data.Add(delver);
            }
            var naoAchados = nomes.Where(n => n.StartsWith("Inexistente", StringComparison.Ordinal)).Select(n => $$"""{"name":"{{n}}"}""");
            return FakeScryfallHandler.Json($$"""{"data":[{{string.Join(",", data)}}],"not_found":[{{string.Join(",", naoAchados)}}]}""");
        });
        var nomes = Enumerable.Range(1, 78).Select(i => $"Inexistente {i}").Prepend("Delver of Secrets").Prepend("Lightning Bolt").ToList();

        var lookup = await catalog.FindByNamesAsync(nomes, Ct);

        // 2 lotes no /cards/collection e 20 tentativas pelo nome exato (o máximo) para os não encontrados.
        Assert.Equal(2, handler.Requests.Count(r => r.Request.Method == HttpMethod.Post));
        Assert.Equal(ScryfallCardCatalog.MaxExactRetries, handler.Requests.Count(r => r.Request.Method == HttpMethod.Get));
        Assert.Equal("Lightning Bolt", lookup.Found["lightning bolt"].Name);
        Assert.Equal("Delver of Secrets // Insectile Aberration", lookup.Found["Delver of Secrets"].Name);
        Assert.Equal(ScryfallCardCatalog.MaxExactRetries, lookup.NotFound.Count);
        Assert.Equal(78 - ScryfallCardCatalog.MaxExactRetries, lookup.Unchecked!.Count); // sem conferir, e fora do cache

        // Na segunda vez, os conferidos vêm do cache, inclusive os "não achei"; só os sem conferir vão de novo
        // (1 lote no /cards/collection e de novo até 20 pelo nome exato).
        var antes = handler.Requests.Count;
        await catalog.FindByNamesAsync(nomes, Ct);
        Assert.Equal(antes + 1 + ScryfallCardCatalog.MaxExactRetries, handler.Requests.Count);
    }

    [Fact]
    public async Task Nome_so_da_frente_que_o_lote_nao_acha_e_buscado_pelo_nome_exato()
    {
        var (catalog, handler) = Criar((request, _) => request.Method == HttpMethod.Post
            ? FakeScryfallHandler.Json("""{"data":[],"not_found":[{"name":"Delver of Secrets"}]}""")
            : FakeScryfallHandler.Fixture("delver-of-secrets.json"));

        var lookup = await catalog.FindByNamesAsync(["Delver of Secrets"], Ct);

        Assert.Equal("Delver of Secrets // Insectile Aberration", lookup.Found["Delver of Secrets"].Name);
        Assert.Empty(lookup.NotFound);
        Assert.Equal("?exact=Delver%20of%20Secrets", handler.Requests[^1].Request.RequestUri!.Query);
    }

    [Fact]
    public async Task Erro_da_Scryfall_vira_CardCatalogUnavailableException()
    {
        var (catalog, _) = Criar((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<CardCatalogUnavailableException>(() => catalog.AutocompleteAsync("bolt", Ct));
    }

    [Fact]
    public async Task Falha_de_rede_vira_CardCatalogUnavailableException()
    {
        var (catalog, _) = Criar((_, _) => throw new HttpRequestException("sem rede"));

        await Assert.ThrowsAsync<CardCatalogUnavailableException>(() => catalog.FindByNameAsync("Lightning Bolt", Ct));
    }

    [Fact]
    public async Task Cliente_configurado_manda_os_cabecalhos_e_tenta_de_novo_depois_do_429()
    {
        var tentativas = 0;
        var handler = new FakeScryfallHandler((_, _) =>
        {
            if (Interlocked.Increment(ref tentativas) == 1)
            {
                var tooMany = FakeScryfallHandler.Json("""{"object":"error","status":429}""", HttpStatusCode.TooManyRequests);
                tooMany.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return tooMany;
            }
            return FakeScryfallHandler.Fixture("autocomplete.json");
        });
        var services = new ServiceCollection().AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MtgDecks"] = "Server=localhost;Database=x;User=x" })
            .Build(), new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Testing" });
        services.AddHttpClient<ICardCatalog, ScryfallCardCatalog>().ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();

        var nomes = await provider.GetRequiredService<ICardCatalog>().AutocompleteAsync("Light", Ct);

        Assert.Equal(3, nomes.Count);
        Assert.Equal(2, tentativas);
        var request = handler.Requests[^1].Request;
        Assert.Contains("MtgDeckManager", request.Headers.UserAgent.ToString());
        Assert.Contains("application/json", request.Headers.Accept.ToString());
    }

    [Fact]
    public async Task Resposta_fora_do_formato_vira_CardCatalogUnavailableException()
    {
        var (catalog, _) = Criar((_, _) => FakeScryfallHandler.Json("<html>manutenção</html>"));

        await Assert.ThrowsAsync<CardCatalogUnavailableException>(() => catalog.AutocompleteAsync("bolt", Ct));
    }

    [Fact]
    public async Task Id_que_a_Scryfall_nao_devolve_fica_no_cache_como_ausente()
    {
        var (catalog, handler) = Criar((_, _) => FakeScryfallHandler.Json("""{"data":[],"not_found":[]}"""));
        var id = Guid.NewGuid();

        Assert.Empty(await catalog.GetByIdsAsync([id], Ct));
        Assert.Empty(await catalog.GetByIdsAsync([id], Ct));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Fila_do_limite_de_taxa_tem_teto_e_recusa_o_excesso()
    {
        var gate = new ScryfallRateGate(TimeProvider.System);
        var dentroDoTeto = (int)(ScryfallRateGate.MaxWait / ScryfallRateGate.MinimumInterval) + 1;

        var esperas = Enumerable.Range(0, dentroDoTeto).Select(_ => gate.WaitTurnAsync(CancellationToken.None)).ToList();

        // Recusa na hora (lança antes de devolver a Task), sem reservar horário.
        Assert.Throws<CardCatalogUnavailableException>(() => { _ = gate.WaitTurnAsync(CancellationToken.None); });
        Assert.Equal(dentroDoTeto, esperas.Count);
    }

    [Fact]
    public async Task Limite_de_taxa_espaca_as_chamadas_em_100_ms()
    {
        var gate = new ScryfallRateGate(TimeProvider.System);
        var relogio = Stopwatch.StartNew();

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => gate.WaitTurnAsync(Ct)));

        // 5 chamadas: a primeira sai na hora, as outras 4 esperam 100 ms cada uma depois da anterior.
        Assert.True(relogio.Elapsed >= TimeSpan.FromMilliseconds(380), $"levou {relogio.Elapsed.TotalMilliseconds} ms");
    }
}
