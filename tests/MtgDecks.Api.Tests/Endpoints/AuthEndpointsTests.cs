using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Api.Tests.Endpoints;

public class AuthEndpointsTests(MySqlFixture db)
{
    private const string Senha = Contas.Senha;
    private const string LoginFalhou = "Nome de usuário ou senha inválidos. Depois de 5 tentativas erradas, a conta fica bloqueada por 5 minutos.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record UserResponse(Guid Id, string UserName, string Email, bool EmailConfirmed);

    private static string NomeUnico(string prefixo = "jogador") => $"{prefixo}-{Guid.NewGuid():N}"[..(prefixo.Length + 13)];

    private static Task<HttpResponseMessage> Cadastrar(HttpClient client, string nome, string? email = null, string senha = Senha) =>
        client.PostAsJsonAsync("/api/auth/register", new { userName = nome, email = email ?? $"{Guid.NewGuid():N}@exemplo.com", password = senha }, Ct);

    /// <summary>Cadastra e confirma o e-mail num "navegador" à parte: a conta fica pronta para entrar.</summary>
    private Task CriarConta(string nome, string? email = null) =>
        Contas.CadastrarConfirmado(db, db.CreateClient(), nome, email, ct: Ct);

    private static Task<HttpResponseMessage> Entrar(HttpClient client, string nome, string senha = Senha, bool rememberMe = false) =>
        client.PostAsJsonAsync("/api/auth/login", new { userName = nome, password = senha, rememberMe }, Ct);

    private static async Task<HttpValidationProblemDetails> Erros(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct))!;

    // ---------- cadastro ----------

    [Fact]
    public async Task Cadastro_cria_a_conta_nao_confirmada_sem_sessao_e_envia_o_codigo()
    {
        var client = db.CreateClient();
        var nome = NomeUnico();
        var email = $"{nome}@exemplo.com";

        var response = await Cadastrar(client, nome, email);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/auth/me", response.Headers.Location?.OriginalString);
        var criado = await response.Content.ReadFromJsonAsync<UserResponse>(Ct);
        Assert.Equal(nome, criado?.UserName);
        Assert.Equal(email, criado?.Email);
        Assert.False(criado?.EmailConfirmed);

        // Sem sessão: a conta só entra depois de confirmar o e-mail (ADR 0013).
        Assert.False(response.Headers.Contains("Set-Cookie"), "o cadastro não deveria abrir sessão");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", Ct)).StatusCode);

        var enviado = Assert.Single(db.Factory.Emails.SentTo(nome));
        Assert.Equal(email, enviado.Email);
        Assert.Matches("^[0-9]{6}$", enviado.Code);
        Assert.Equal(TimeSpan.FromMinutes(15), enviado.Validity);
    }

    [Fact]
    public async Task Cookie_de_sessao_e_HttpOnly_Secure_e_SameSite_Strict()
    {
        var client = db.CreateClient();
        var nome = NomeUnico();
        await Cadastrar(client, nome);

        var response = await Contas.Confirmar(db, client, nome, Ct);

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("mtgdecks.auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cadastro_remove_os_espacos_das_pontas_do_nome()
    {
        var nome = NomeUnico();

        var response = await Cadastrar(db.CreateClient(), $"   {nome}  ");

        Assert.Equal(nome, (await response.Content.ReadFromJsonAsync<UserResponse>(Ct))?.UserName);
    }

    [Fact]
    public async Task Nome_ja_usado_com_outras_maiusculas_responde_409()
    {
        var nome = NomeUnico("Ana");
        await Cadastrar(db.CreateClient(), nome);

        var response = await Cadastrar(db.CreateClient(), $" {nome.ToUpperInvariant()} ");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var erros = await Erros(response);
        Assert.Equal(["Esse nome de usuário já está em uso."], erros.Errors["userName"]);
    }

    [Fact]
    public async Task Email_ja_usado_com_outras_maiusculas_responde_409()
    {
        var email = $"{Guid.NewGuid():N}@exemplo.com";
        await Cadastrar(db.CreateClient(), NomeUnico(), email);

        var response = await Cadastrar(db.CreateClient(), NomeUnico(), email.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(["Esse e-mail já está cadastrado."], (await Erros(response)).Errors["email"]);
    }

    [Fact]
    public async Task Acentos_diferenciam_nomes_de_usuario()
    {
        // A collation padrão do MySQL ignoraria acentos; as colunas normalizadas usam comparação binária.
        var sufixo = Guid.NewGuid().ToString("N")[..10];

        var semAcento = await Cadastrar(db.CreateClient(), $"jose-{sufixo}");
        var comAcento = await Cadastrar(db.CreateClient(), $"josé-{sufixo}");

        Assert.Equal(HttpStatusCode.Created, semAcento.StatusCode);
        Assert.Equal(HttpStatusCode.Created, comAcento.StatusCode);
    }

    [Fact]
    public async Task Mesmo_nome_digitado_com_acento_composto_ou_decomposto_e_a_mesma_conta()
    {
        var sufixo = Guid.NewGuid().ToString("N")[..10];
        var composto = $"josé-{sufixo}";   // é como um caractere só (NFC)
        var decomposto = $"josé-{sufixo}"; // e + acento agudo combinante (NFD)

        await Cadastrar(db.CreateClient(), composto);
        var response = await Cadastrar(db.CreateClient(), decomposto);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Senha_com_maiuscula_acentuada_e_aceita_no_cadastro()
    {
        // O validador padrão do Identity só entende A-Z e recusaria; o do Domain usa as categorias do Unicode.
        var response = await Cadastrar(db.CreateClient(), NomeUnico(), senha: "Çbcdef1!");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Cadastros_simultaneos_com_o_mesmo_nome_criam_uma_conta_so()
    {
        var nome = NomeUnico();

        var respostas = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Cadastrar(db.CreateClient(), nome)));

        Assert.Single(respostas, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(respostas.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact]
    public async Task Nome_com_emoji_e_espacos_no_meio_e_aceito()
    {
        var nome = $"🐉 Dragão {Guid.NewGuid():N}"[..20];

        var response = await Cadastrar(db.CreateClient(), nome);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(nome, (await response.Content.ReadFromJsonAsync<UserResponse>(Ct))?.UserName);
    }

    [Fact]
    public async Task Senha_fraca_responde_400_com_os_erros_da_senha()
    {
        var response = await Cadastrar(db.CreateClient(), NomeUnico(), senha: "abc");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = await Erros(response);
        Assert.Equal(["password"], erros.Errors.Keys);
        Assert.Equal(4, erros.Errors["password"].Length); // tamanho, maiúscula, número e caractere especial
    }

    [Fact]
    public async Task Cadastro_vazio_responde_400_com_todos_os_campos()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/register", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["email", "password", "userName"], (await Erros(response)).Errors.Keys.Order());
    }

    [Fact]
    public async Task Nome_com_51_caracteres_responde_400()
    {
        var response = await Cadastrar(db.CreateClient(), new string('a', 51));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("userName", (await Erros(response)).Errors.Keys);
    }

    [Fact]
    public async Task Nome_que_imita_outro_com_caractere_invisivel_responde_400()
    {
        var nome = NomeUnico("Ana");
        await Cadastrar(db.CreateClient(), nome);
        var espacoDeLarguraZero = char.ConvertFromUtf32(0x200B);

        var response = await Cadastrar(db.CreateClient(), nome + espacoDeLarguraZero);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["O nome de usuário não pode ter caracteres invisíveis ou de controle."], (await Erros(response)).Errors["userName"]);
    }

    // ---------- login ----------

    [Fact]
    public async Task Login_ignora_maiusculas_e_espacos_no_nome()
    {
        var nome = NomeUnico("Liliana");
        await CriarConta(nome);
        var outroNavegador = db.CreateClient();

        var response = await Entrar(outroNavegador, $"  {nome.ToLowerInvariant()} ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(nome, (await outroNavegador.GetFromJsonAsync<UserResponse>("/api/auth/me", Ct))?.UserName);
    }

    [Fact]
    public async Task Senha_errada_e_usuario_inexistente_tem_a_mesma_resposta()
    {
        var nome = NomeUnico();
        await CriarConta(nome);

        var senhaErrada = await Entrar(db.CreateClient(), nome, "Errada#123");
        var inexistente = await Entrar(db.CreateClient(), NomeUnico("ninguem"));

        Assert.Equal(HttpStatusCode.Unauthorized, senhaErrada.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, inexistente.StatusCode);
        var a = await senhaErrada.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        var b = await inexistente.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal(a?.Detail, b?.Detail);
        Assert.Equal(LoginFalhou, a?.Detail);
    }

    [Fact]
    public async Task Senha_acima_de_128_caracteres_no_login_responde_401()
    {
        var nome = NomeUnico();
        await CriarConta(nome);

        var response = await Entrar(db.CreateClient(), nome, Senha + new string('x', 200));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Cinco_senhas_erradas_bloqueiam_a_conta_por_cinco_minutos_sem_revelar_que_ela_existe()
    {
        var nome = NomeUnico();
        await CriarConta(nome);
        var client = db.CreateClient();

        for (var tentativa = 1; tentativa <= 5; tentativa++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Entrar(client, nome, "Errada#123")).StatusCode);
        }
        var comSenhaCerta = await Entrar(client, nome);
        var inexistente = await Entrar(client, NomeUnico("ninguem"));

        // Bloqueada, a conta responde igual a um usuário que não existe (senão o bloqueio revelaria quem tem conta).
        Assert.Equal(HttpStatusCode.Unauthorized, comSenhaCerta.StatusCode);
        Assert.Equal(
            (await inexistente.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Detail,
            (await comSenhaCerta.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Detail);

        // O fim do bloqueio volta do MySQL em UTC (a coluna é datetime, sem fuso).
        await using var scope = db.Factory.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(nome);
        var restante = user!.LockoutEnd!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(restante, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.5));
    }

    [Fact]
    public async Task Tentativas_simultaneas_contam_todas_para_o_bloqueio()
    {
        var nome = NomeUnico();
        await CriarConta(nome);

        // 10 palpites ao mesmo tempo: sem serializar por usuário, quase todos se perdiam no ConcurrencyStamp do Identity.
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Entrar(db.CreateClient(), nome, "Errada#123")));

        await using var scope = db.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        Assert.True(await users.IsLockedOutAsync((await users.FindByNameAsync(nome))!), "a conta deveria estar bloqueada");
    }

    // ---------- login com o e-mail não confirmado (ADR 0013) ----------

    [Fact]
    public async Task Login_com_senha_certa_e_e_mail_nao_confirmado_responde_403_com_o_code_sem_sessao()
    {
        var nome = NomeUnico();
        await Cadastrar(db.CreateClient(), nome);
        var client = db.CreateClient();

        var response = await Entrar(client, nome);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problema = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        Assert.Equal("Confirme seu e-mail para entrar.", problema.Title);
        Assert.Equal("email_not_confirmed", problema.Extensions["code"]?.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"), "conta não confirmada não pode abrir sessão");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_com_senha_errada_e_e_mail_nao_confirmado_tem_a_resposta_generica()
    {
        // Sem a senha certa, ninguém descobre que a conta existe nem que falta confirmar.
        var nome = NomeUnico();
        await Cadastrar(db.CreateClient(), nome);

        var response = await Entrar(db.CreateClient(), nome, "Errada#123");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(LoginFalhou, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Detail);
    }

    [Fact]
    public async Task Conta_nao_confirmada_tambem_bloqueia_e_bloqueada_nao_revela_que_falta_confirmar()
    {
        var nome = NomeUnico();
        await Cadastrar(db.CreateClient(), nome);
        var client = db.CreateClient();

        for (var tentativa = 1; tentativa <= 5; tentativa++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Entrar(client, nome, "Errada#123")).StatusCode);
        }
        var comSenhaCerta = await Entrar(client, nome);

        Assert.Equal(HttpStatusCode.Unauthorized, comSenhaCerta.StatusCode);
        Assert.Equal(LoginFalhou, (await comSenhaCerta.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Detail);
    }

    [Fact]
    public async Task Login_vazio_responde_400()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/login", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["password", "userName"], (await Erros(response)).Errors.Keys.Order());
    }

    [Fact]
    public async Task Lembrar_de_mim_deixa_o_cookie_persistente()
    {
        var nome = NomeUnico();
        await CriarConta(nome);

        var sessao = await Entrar(db.CreateClient(), nome);
        var persistente = await Entrar(db.CreateClient(), nome, rememberMe: true);

        static string Cookie(HttpResponseMessage r) => r.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("mtgdecks.auth=", StringComparison.Ordinal));
        Assert.DoesNotContain("expires=", Cookie(sessao), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", Cookie(persistente), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- sessão ----------

    [Fact]
    public async Task Me_sem_login_responde_401_sem_redirecionar()
    {
        var response = await db.CreateClient().GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Logout_encerra_a_sessao()
    {
        var client = db.CreateClient();
        await Contas.CadastrarConfirmado(db, client, NomeUnico(), ct: Ct);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me", Ct)).StatusCode);

        var logout = await client.PostAsync("/api/auth/logout", null, Ct);
        var me = await client.GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task Logout_sem_sessao_tambem_responde_204()
    {
        var response = await db.CreateClient().PostAsync("/api/auth/logout", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
