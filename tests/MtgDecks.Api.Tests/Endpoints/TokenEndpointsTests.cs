using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MtgDecks.Infrastructure.Identity;
using MtgDecks.Infrastructure.Persistence;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>Autenticação por token do app mobile (ADR 0010): JWT de acesso + refresh token com rotação.</summary>
public class TokenEndpointsTests(MySqlFixture db)
{
    private const string Senha = "Senha#123";
    private const string LoginFalhou = "Nome de usuário ou senha inválidos. Depois de 5 tentativas erradas, a conta fica bloqueada por 5 minutos.";
    private const string RefreshFalhou = "A sessão expirou ou não vale mais. Entre de novo com nome de usuário e senha.";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record UserResponse(Guid Id, string UserName, string Email, bool EmailConfirmed);

    private sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);

    private static string NomeUnico(string prefixo = "mobile") => $"{prefixo}-{Guid.NewGuid():N}"[..(prefixo.Length + 13)];

    /// <summary>Conta com o e-mail já confirmado (só ela recebe token, ADR 0013).</summary>
    private async Task<string> CriarConta()
    {
        var nome = NomeUnico();
        await Contas.CadastrarConfirmado(db, db.CreateClient(), nome, ct: Ct);
        return nome;
    }

    private Task<HttpResponseMessage> PedirToken(string nome, string senha = Senha) =>
        db.CreateClient().PostAsJsonAsync("/api/auth/token", new { userName = nome, password = senha }, Ct);

    private async Task<TokenResponse> Token(string nome)
    {
        var response = await PedirToken(nome);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;
    }

    private Task<HttpResponseMessage> Renovar(string? refreshToken) =>
        db.CreateClient().PostAsJsonAsync("/api/auth/token/refresh", new { refreshToken }, Ct);

    private Task<HttpResponseMessage> Me(string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return db.CreateClient().SendAsync(request, Ct);
    }

    private static async Task<string?> Detalhe(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))?.Detail;

    // ---------- emissão ----------

    [Fact]
    public async Task Token_com_usuario_e_senha_devolve_access_e_refresh_sem_cookie()
    {
        var nome = await CriarConta();

        var response = await PedirToken($"  {nome.ToUpperInvariant()} ");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;
        Assert.Equal("Bearer", token.TokenType);
        Assert.Equal(15 * 60, token.ExpiresIn);
        Assert.False(string.IsNullOrEmpty(token.AccessToken));
        Assert.True(token.RefreshToken.Length >= 43, "o refresh token deveria ter pelo menos 32 bytes");
        Assert.True(response.Headers.CacheControl?.NoStore, "a resposta com token não pode ir para cache");
        Assert.False(response.Headers.Contains("Set-Cookie"), "o token não deveria abrir sessão por cookie");
    }

    [Fact]
    public async Task Access_token_tem_as_claims_minimas_e_nao_carrega_o_security_stamp()
    {
        var nome = await CriarConta();
        var token = await Token(nome);

        var jwt = new JsonWebToken(token.AccessToken);

        Assert.Equal("HS256", jwt.Alg);
        Assert.Equal(nome, jwt.GetClaim("name").Value);
        Assert.True(Guid.TryParse(jwt.Subject, out _));
        Assert.False(string.IsNullOrEmpty(jwt.Id));
        Assert.InRange(jwt.ValidTo - jwt.IssuedAt, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(16));

        await using var scope = db.Factory.Services.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(nome);
        Assert.DoesNotContain(user!.SecurityStamp!, token.AccessToken + jwt.EncodedPayload, StringComparison.Ordinal);
        Assert.NotEqual(user.SecurityStamp, jwt.GetClaim(TokenService.StampClaim).Value);
    }

    [Fact]
    public async Task Senha_errada_e_usuario_inexistente_tem_a_mesma_resposta_do_login_por_cookie()
    {
        var nome = await CriarConta();

        var senhaErrada = await PedirToken(nome, "Errada#123");
        var inexistente = await PedirToken(NomeUnico("ninguem"));

        Assert.Equal(HttpStatusCode.Unauthorized, senhaErrada.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, inexistente.StatusCode);
        Assert.Equal(LoginFalhou, await Detalhe(senhaErrada));
        Assert.Equal(LoginFalhou, await Detalhe(inexistente));
    }

    [Fact]
    public async Task Conta_sem_e_mail_confirmado_recebe_403_com_o_code_e_sem_token()
    {
        var nome = NomeUnico();
        Assert.Equal(HttpStatusCode.Created, (await Contas.Cadastrar(db.CreateClient(), nome, ct: Ct)).StatusCode);

        var response = await PedirToken(nome);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problema = (await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct))!;
        Assert.Equal("Confirme seu e-mail para entrar.", problema.Title);
        Assert.Equal("email_not_confirmed", problema.Extensions["code"]?.ToString());
        Assert.DoesNotContain("accessToken", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conta_sem_e_mail_confirmado_com_senha_errada_recebe_o_401_generico()
    {
        var nome = NomeUnico();
        await Contas.Cadastrar(db.CreateClient(), nome, ct: Ct);

        var response = await PedirToken(nome, "Errada#123");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(LoginFalhou, await Detalhe(response));
    }

    [Fact]
    public async Task Senha_acima_de_128_caracteres_no_token_responde_401()
    {
        var nome = await CriarConta();

        var response = await PedirToken(nome, Senha + new string('x', 200));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Pedido_de_token_vazio_responde_400()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/token", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        Assert.Equal(["password", "userName"], erros!.Errors.Keys.Order());
    }

    [Fact]
    public async Task Cinco_senhas_erradas_no_token_bloqueiam_a_conta_tambem_para_o_cookie()
    {
        var nome = await CriarConta();

        for (var tentativa = 1; tentativa <= 5; tentativa++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await PedirToken(nome, "Errada#123")).StatusCode);
        }
        var tokenComSenhaCerta = await PedirToken(nome);
        var cookieComSenhaCerta = await db.CreateClient().PostAsJsonAsync("/api/auth/login", new { userName = nome, password = Senha }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, tokenComSenhaCerta.StatusCode);
        Assert.Equal(LoginFalhou, await Detalhe(tokenComSenhaCerta));
        Assert.Equal(HttpStatusCode.Unauthorized, cookieComSenhaCerta.StatusCode);
    }

    [Fact]
    public async Task Tentativas_simultaneas_no_token_contam_todas_para_o_bloqueio()
    {
        var nome = await CriarConta();

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PedirToken(nome, "Errada#123")));

        await using var scope = db.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        Assert.True(await users.IsLockedOutAsync((await users.FindByNameAsync(nome))!), "a conta deveria estar bloqueada");
    }

    // ---------- uso do access token ----------

    [Fact]
    public async Task Access_token_funciona_no_me_sem_receber_cookie()
    {
        var nome = await CriarConta();
        var token = await Token(nome);

        var response = await Me(token.AccessToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(nome, (await response.Content.ReadFromJsonAsync<UserResponse>(Ct))?.UserName);
        Assert.False(response.Headers.Contains("Set-Cookie"), "requisição com Bearer não deveria receber cookie");
    }

    [Fact]
    public async Task Bearer_invalido_responde_401_sem_redirecionar_nem_cookie()
    {
        var response = await Me("isto-nao-e-um-jwt");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Contains(response.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
    }

    [Fact]
    public async Task Bearer_invalido_nao_cai_no_cookie_da_mesma_requisicao()
    {
        // Um "navegador" logado por cookie que manda também um Bearer: vale o Bearer, que é inválido.
        var client = db.CreateClient();
        var nome = NomeUnico();
        await Contas.CadastrarConfirmado(db, client, nome, ct: Ct);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me", Ct)).StatusCode);

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalido");
        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Access_token_expirado_responde_401()
    {
        var nome = await CriarConta();
        var valido = new JsonWebToken((await Token(nome)).AccessToken);
        var agora = DateTime.UtcNow;

        var expirado = Assinar(valido, db.Factory.SigningKey, emitidoEm: agora.AddMinutes(-20), expiraEm: agora.AddMinutes(-5));
        var aindaValido = Assinar(valido, db.Factory.SigningKey, emitidoEm: agora.AddMinutes(-1), expiraEm: agora.AddMinutes(5));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Me(expirado)).StatusCode);
        // O mesmo token, só que dentro da validade, passa: o 401 acima foi pela expiração.
        Assert.Equal(HttpStatusCode.OK, (await Me(aindaValido)).StatusCode);
    }

    [Fact]
    public async Task Access_token_assinado_com_outra_chave_responde_401()
    {
        var nome = await CriarConta();
        var valido = new JsonWebToken((await Token(nome)).AccessToken);
        var agora = DateTime.UtcNow;

        var falsificado = Assinar(valido, new byte[32], emitidoEm: agora, expiraEm: agora.AddMinutes(10));

        Assert.Equal(HttpStatusCode.Unauthorized, (await Me(falsificado)).StatusCode);
    }

    [Fact]
    public async Task Troca_do_security_stamp_invalida_o_access_token_e_o_refresh_token()
    {
        // É o que a troca de senha faz no Identity.
        var nome = await CriarConta();
        var token = await Token(nome);

        await using (var scope = db.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            await users.UpdateSecurityStampAsync((await users.FindByNameAsync(nome))!);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Me(token.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Renovar(token.RefreshToken)).StatusCode);
    }

    // ---------- refresh ----------

    [Fact]
    public async Task Refresh_devolve_um_par_novo_que_funciona()
    {
        var nome = await CriarConta();
        var primeiro = await Token(nome);

        var response = await Renovar(primeiro.RefreshToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var segundo = (await response.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;
        Assert.NotEqual(primeiro.RefreshToken, segundo.RefreshToken);
        Assert.NotEqual(primeiro.AccessToken, segundo.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await Me(segundo.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Renovar(segundo.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Reusar_um_refresh_token_ja_trocado_revoga_a_familia_inteira()
    {
        var nome = await CriarConta();
        var primeiro = await Token(nome);
        var segundo = (await (await Renovar(primeiro.RefreshToken)).Content.ReadFromJsonAsync<TokenResponse>(Ct))!;

        var reuso = await Renovar(primeiro.RefreshToken);
        var depoisDoReuso = await Renovar(segundo.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, reuso.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, depoisDoReuso.StatusCode);
        Assert.Equal(RefreshFalhou, await Detalhe(depoisDoReuso));
    }

    [Fact]
    public async Task Reuso_nao_afeta_outra_familia_do_mesmo_usuario()
    {
        // Celular e tablet: cada login abre uma família.
        var nome = await CriarConta();
        var celular = await Token(nome);
        var tablet = await Token(nome);

        await Renovar(celular.RefreshToken);
        await Renovar(celular.RefreshToken); // reuso no celular

        Assert.Equal(HttpStatusCode.OK, (await Renovar(tablet.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Trocas_simultaneas_do_mesmo_refresh_token_nao_abrem_duas_sessoes()
    {
        var nome = await CriarConta();
        var token = await Token(nome);

        var respostas = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Renovar(token.RefreshToken)));

        var sucessos = respostas.Where(r => r.StatusCode == HttpStatusCode.OK).ToList();
        Assert.True(sucessos.Count <= 1, $"no máximo uma troca deveria passar, passaram {sucessos.Count}");
        Assert.All(respostas.Except(sucessos), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        // As outras contaram como reuso: a família caiu, inclusive o token da troca que passou.
        foreach (var sucesso in sucessos)
        {
            var novo = (await sucesso.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;
            Assert.Equal(HttpStatusCode.Unauthorized, (await Renovar(novo.RefreshToken)).StatusCode);
        }
    }

    [Fact]
    public async Task Refresh_token_expirado_responde_401()
    {
        var nome = await CriarConta();
        var token = await Token(nome);
        await using (var scope = db.Factory.Services.CreateAsyncScope())
        {
            var userId = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(nome))!.Id;
            var passado = DateTimeOffset.UtcNow.AddMinutes(-1);
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens
                .Where(t => t.UserId == userId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, passado), Ct);
        }

        var response = await Renovar(token.RefreshToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_token_desconhecido_responde_401()
    {
        var response = await Renovar("dGVzdGUtZGUtdG9rZW4tcXVlLW5hby1leGlzdGUtYWluZGE");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(RefreshFalhou, await Detalhe(response));
    }

    [Fact]
    public async Task Refresh_sem_token_responde_400()
    {
        var response = await Renovar(null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var erros = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        Assert.Equal(["refreshToken"], erros!.Errors.Keys);
    }

    [Fact]
    public async Task Refresh_token_fica_no_banco_so_como_hash()
    {
        var nome = await CriarConta();
        var token = await Token(nome);

        await using var scope = db.Factory.Services.CreateAsyncScope();
        var userId = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByNameAsync(nome))!.Id;
        var salvo = await scope.ServiceProvider.GetRequiredService<AppDbContext>().RefreshTokens.SingleAsync(t => t.UserId == userId, Ct);

        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token.RefreshToken)), salvo.TokenHash);
        Assert.InRange(salvo.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromDays(29), TimeSpan.FromDays(30.1));
    }

    // ---------- revoke ----------

    [Fact]
    public async Task Revoke_invalida_o_refresh_token()
    {
        var nome = await CriarConta();
        var token = await Token(nome);

        var revoke = await db.CreateClient().PostAsJsonAsync("/api/auth/token/revoke", new { refreshToken = token.RefreshToken }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Renovar(token.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Revoke_de_token_desconhecido_tambem_responde_204()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/token/revoke", new { refreshToken = "nao-existe" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Revoke_sem_token_responde_400()
    {
        var response = await db.CreateClient().PostAsJsonAsync("/api/auth/token/revoke", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Reassina as claims de um token de verdade, com outra validade ou outra chave.</summary>
    private static string Assinar(JsonWebToken modelo, byte[] chave, DateTime emitidoEm, DateTime expiraEm) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = modelo.Issuer,
            Audience = modelo.Audiences.Single(),
            IssuedAt = emitidoEm,
            NotBefore = emitidoEm,
            Expires = expiraEm,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(chave), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = modelo.Subject,
                ["name"] = modelo.GetClaim("name").Value,
                ["jti"] = Guid.NewGuid().ToString(),
                [TokenService.StampClaim] = modelo.GetClaim(TokenService.StampClaim).Value,
            },
        });
}
