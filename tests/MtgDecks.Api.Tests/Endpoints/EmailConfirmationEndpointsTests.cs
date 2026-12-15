using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MtgDecks.Infrastructure.Identity;
using MtgDecks.Infrastructure.Persistence;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>Confirmação de e-mail por código (ADR 0013): confirmar, errar, expirar e reenviar.</summary>
public class EmailConfirmationEndpointsTests(MySqlFixture db)
{
    private const string CodigoInvalido = "Código inválido ou expirado. Peça um novo código.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record UserResponse(Guid Id, string UserName, string Email, bool EmailConfirmed);

    private static string NomeUnico(string prefixo = "confirma") => $"{prefixo}-{Guid.NewGuid():N}"[..(prefixo.Length + 13)];

    private FakeConfirmationCodeSender Emails => db.Factory.Emails;

    private static Task<HttpResponseMessage> Confirmar(HttpClient client, string nome, string codigo) =>
        client.PostAsJsonAsync("/api/auth/confirm-email", new { userName = nome, code = codigo }, Ct);

    private static Task<HttpResponseMessage> Reenviar(HttpClient client, string nome) =>
        client.PostAsJsonAsync("/api/auth/confirm-email/resend", new { userName = nome }, Ct);

    private static async Task<string[]> ErrosDoCodigo(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct))!;
        Assert.Equal(["code"], erros.Errors.Keys);
        return erros.Errors["code"];
    }

    /// <summary>Um código de 6 dígitos diferente do certo.</summary>
    private static string Errado(string certo) =>
        ((int.Parse(certo, CultureInfo.InvariantCulture) + 1) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    private async Task<string> CadastrarSemConfirmar(HttpClient? client = null)
    {
        var nome = NomeUnico();
        Assert.Equal(HttpStatusCode.Created, (await Contas.Cadastrar(client ?? db.CreateClient(), nome, ct: Ct)).StatusCode);
        return nome;
    }

    /// <summary>A mesma API, com um relógio controlado pelo teste (o banco é o mesmo).</summary>
    private (WebApplicationFactory<Program> Factory, HttpClient Client) ComRelogio(RelogioDeTeste relogio)
    {
        var factory = db.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(relogio);
        }));
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        return (factory, client);
    }

    // ---------- confirmar ----------

    [Fact]
    public async Task Codigo_certo_confirma_e_abre_a_sessao()
    {
        var nome = await CadastrarSemConfirmar();
        var outroNavegador = db.CreateClient();

        var response = await Confirmar(outroNavegador, $"  {nome.ToUpperInvariant()} ", $" {Emails.LastCode(nome)} ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var confirmado = (await response.Content.ReadFromJsonAsync<UserResponse>(Ct))!;
        Assert.Equal(nome, confirmado.UserName);
        Assert.True(confirmado.EmailConfirmed);

        // Sessão como a do login sem "lembrar de mim": cookie sem data de expiração.
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("mtgdecks.auth=", StringComparison.Ordinal));
        Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        var me = await outroNavegador.GetFromJsonAsync<UserResponse>("/api/auth/me", Ct);
        Assert.Equal(confirmado, me);

        // Daqui em diante, o login com senha funciona.
        var login = await db.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = nome, password = Contas.Senha }, Ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Codigo_fica_no_banco_so_como_hash_e_some_depois_de_confirmar()
    {
        var nome = await CadastrarSemConfirmar();
        var codigo = Emails.LastCode(nome);

        await using (var scope = db.Factory.Services.CreateAsyncScope())
        {
            var userId = (await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>().FindByNameAsync(nome))!.Id;
            var salvo = await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailConfirmationCodes.AsNoTracking().SingleAsync(c => c.UserId == userId, Ct);
            Assert.Equal(EmailConfirmationService.Hash(userId, codigo), salvo.CodeHash);
            Assert.Equal(0, salvo.Attempts);
            Assert.InRange(salvo.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15.1));
        }

        Assert.Equal(HttpStatusCode.OK, (await Confirmar(db.CreateClient(), nome, codigo)).StatusCode);

        await using (var scope = db.Factory.Services.CreateAsyncScope())
        {
            var userId = (await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>().FindByNameAsync(nome))!.Id;
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailConfirmationCodes.AnyAsync(c => c.UserId == userId, Ct));
        }
    }

    [Fact]
    public async Task Codigo_errado_usuario_inexistente_formato_errado_e_conta_ja_confirmada_tem_a_mesma_resposta()
    {
        var pendente = await CadastrarSemConfirmar();
        var confirmada = await CadastrarSemConfirmar();
        var codigoDaConfirmada = Emails.LastCode(confirmada);
        Assert.Equal(HttpStatusCode.OK, (await Confirmar(db.CreateClient(), confirmada, codigoDaConfirmada)).StatusCode);

        var respostas = new[]
        {
            await Confirmar(db.CreateClient(), pendente, Errado(Emails.LastCode(pendente))),
            await Confirmar(db.CreateClient(), NomeUnico("ninguem"), "123456"),
            await Confirmar(db.CreateClient(), pendente, "12ab56"),
            // Já confirmada: nem o código que valia antes serve mais.
            await Confirmar(db.CreateClient(), confirmada, codigoDaConfirmada),
        };

        foreach (var response in respostas)
        {
            Assert.Equal([CodigoInvalido], await ErrosDoCodigo(response));
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }

    [Fact]
    public async Task Cinco_erros_invalidam_o_codigo()
    {
        var nome = await CadastrarSemConfirmar();
        var certo = Emails.LastCode(nome);

        for (var tentativa = 1; tentativa <= 5; tentativa++)
        {
            Assert.Equal([CodigoInvalido], await ErrosDoCodigo(await Confirmar(db.CreateClient(), nome, Errado(certo))));
        }

        Assert.Equal([CodigoInvalido], await ErrosDoCodigo(await Confirmar(db.CreateClient(), nome, certo)));
    }

    [Fact]
    public async Task Quatro_erros_ainda_deixam_o_codigo_certo_passar()
    {
        var nome = await CadastrarSemConfirmar();
        var certo = Emails.LastCode(nome);

        for (var tentativa = 1; tentativa <= 4; tentativa++)
        {
            await Confirmar(db.CreateClient(), nome, Errado(certo));
        }

        Assert.Equal(HttpStatusCode.OK, (await Confirmar(db.CreateClient(), nome, certo)).StatusCode);
    }

    [Fact]
    public async Task Tentativas_simultaneas_contam_todas()
    {
        // 10 palpites ao mesmo tempo: sem o UPDATE condicional, vários leriam "0 tentativas" e passariam do limite.
        var nome = await CadastrarSemConfirmar();
        var certo = Emails.LastCode(nome);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Confirmar(db.CreateClient(), nome, Errado(certo))));

        Assert.Equal([CodigoInvalido], await ErrosDoCodigo(await Confirmar(db.CreateClient(), nome, certo)));
    }

    [Fact]
    public async Task Codigo_expirado_responde_400_e_um_novo_codigo_resolve()
    {
        var relogio = new RelogioDeTeste();
        var (factory, client) = ComRelogio(relogio);
        await using var _ = factory;
        var nome = await CadastrarSemConfirmar(client);
        var vencido = Emails.LastCode(nome);

        // O banco guarda as datas com precisão de segundo (arredondando): 1 s a mais tira o teste da borda.
        relogio.Avancar(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));

        Assert.Equal([CodigoInvalido], await ErrosDoCodigo(await Confirmar(client, nome, vencido)));
        Assert.Equal(HttpStatusCode.Accepted, (await Reenviar(client, nome)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Confirmar(client, nome, Emails.LastCode(nome))).StatusCode);
    }

    [Fact]
    public async Task Codigo_vale_ate_quase_15_minutos()
    {
        var relogio = new RelogioDeTeste();
        var (factory, client) = ComRelogio(relogio);
        await using var _ = factory;
        var nome = await CadastrarSemConfirmar(client);

        relogio.Avancar(TimeSpan.FromMinutes(14));

        Assert.Equal(HttpStatusCode.OK, (await Confirmar(client, nome, Emails.LastCode(nome))).StatusCode);
    }

    [Fact]
    public async Task Confirmacao_vazia_responde_400_com_os_campos()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/confirm-email", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct))!;
        Assert.Equal(["code", "userName"], erros.Errors.Keys.Order());
    }

    // ---------- reenviar ----------

    [Fact]
    public async Task Reenvio_antes_de_60_segundos_nao_envia_e_depois_envia_um_codigo_que_invalida_o_anterior()
    {
        var relogio = new RelogioDeTeste();
        var (factory, client) = ComRelogio(relogio);
        await using var _ = factory;
        var nome = await CadastrarSemConfirmar(client);
        var primeiro = Emails.LastCode(nome);

        relogio.Avancar(TimeSpan.FromSeconds(59));
        var cedo = await Reenviar(client, nome);

        Assert.Equal(HttpStatusCode.Accepted, cedo.StatusCode);
        Assert.Single(Emails.SentTo(nome));

        // O banco guarda as datas com precisão de segundo (arredondando): 61 s tira o teste da borda.
        relogio.Avancar(TimeSpan.FromSeconds(2));
        var depois = await Reenviar(client, nome);

        Assert.Equal(HttpStatusCode.Accepted, depois.StatusCode);
        Assert.Equal(2, Emails.SentTo(nome).Count);
        var segundo = Emails.LastCode(nome);
        if (segundo != primeiro) // 1 chance em 1 milhão de o sorteio repetir o código
        {
            Assert.Equal([CodigoInvalido], await ErrosDoCodigo(await Confirmar(client, nome, primeiro)));
        }
        Assert.Equal(HttpStatusCode.OK, (await Confirmar(client, nome, segundo)).StatusCode);
    }

    [Fact]
    public async Task Reenvio_zera_as_tentativas()
    {
        var relogio = new RelogioDeTeste();
        var (factory, client) = ComRelogio(relogio);
        await using var _ = factory;
        var nome = await CadastrarSemConfirmar(client);
        var primeiro = Emails.LastCode(nome);
        for (var tentativa = 1; tentativa <= 5; tentativa++)
        {
            await Confirmar(client, nome, Errado(primeiro));
        }

        relogio.Avancar(TimeSpan.FromSeconds(61));
        await Reenviar(client, nome);

        Assert.Equal(HttpStatusCode.OK, (await Confirmar(client, nome, Emails.LastCode(nome))).StatusCode);
    }

    [Fact]
    public async Task Reenvio_de_usuario_inexistente_responde_202_sem_corpo_e_sem_envio()
    {
        var nome = NomeUnico("ninguem");

        var response = await Reenviar(db.CreateClient(), nome);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Empty(Emails.SentTo(nome));
    }

    [Fact]
    public async Task Reenvio_de_conta_ja_confirmada_responde_202_sem_envio()
    {
        var relogio = new RelogioDeTeste();
        var (factory, client) = ComRelogio(relogio);
        await using var _ = factory;
        var nome = await CadastrarSemConfirmar(client);
        Assert.Equal(HttpStatusCode.OK, (await Confirmar(client, nome, Emails.LastCode(nome))).StatusCode);

        relogio.Avancar(TimeSpan.FromMinutes(5));
        var response = await Reenviar(client, nome);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Single(Emails.SentTo(nome));
    }

    [Fact]
    public async Task Reenvio_sem_nome_responde_400()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/confirm-email/resend", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct))!;
        Assert.Equal(["userName"], erros.Errors.Keys);
    }

    [Fact]
    public async Task Conta_sem_codigo_gravado_recebe_um_no_reenvio()
    {
        // O cadastro grava a conta e depois o código; se o segundo passo falhar, o reenvio cria o código.
        var nome = await CadastrarSemConfirmar();
        await using (var scope = db.Factory.Services.CreateAsyncScope())
        {
            var userId = (await scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>().FindByNameAsync(nome))!.Id;
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().EmailConfirmationCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.Accepted, (await Reenviar(db.CreateClient(), nome)).StatusCode);

        Assert.Equal(2, Emails.SentTo(nome).Count);
        Assert.Equal(HttpStatusCode.OK, (await Confirmar(db.CreateClient(), nome, Emails.LastCode(nome))).StatusCode);
    }
}
