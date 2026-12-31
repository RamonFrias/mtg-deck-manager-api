using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>Não precisa de banco: o limite age antes do endpoint, e login vazio responde 400 sem consultar nada.</summary>
public class AuthRateLimitTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Passar_do_limite_responde_429_com_Retry_After()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory
            .WithWebHostBuilder(b => b.UseSetting("RateLimiting:AuthPermitLimit", "2"))
            .CreateClient();

        var primeira = await client.PostAsJsonAsync("/api/auth/login", new { }, ct);
        var segunda = await client.PostAsJsonAsync("/api/auth/login", new { }, ct);
        var terceira = await client.PostAsJsonAsync("/api/auth/register", new { }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, primeira.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, segunda.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, terceira.StatusCode);
        Assert.True(terceira.Headers.RetryAfter is not null, "esperava o cabeçalho Retry-After");
        Assert.Equal("application/problem+json", terceira.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Token_do_app_divide_o_limite_com_o_login()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory
            .WithWebHostBuilder(b => b.UseSetting("RateLimiting:AuthPermitLimit", "2"))
            .CreateClient();

        var login = await client.PostAsJsonAsync("/api/auth/login", new { }, ct);
        var token = await client.PostAsJsonAsync("/api/auth/token", new { }, ct);
        var passouDoLimite = await client.PostAsJsonAsync("/api/auth/token", new { }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, login.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, token.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, passouDoLimite.StatusCode);
        Assert.True(passouDoLimite.Headers.RetryAfter is not null, "esperava o cabeçalho Retry-After");
    }

    [Fact]
    public async Task Confirmacao_de_e_mail_e_reenvio_dividem_o_limite_com_o_login()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = factory
            .WithWebHostBuilder(b => b.UseSetting("RateLimiting:AuthPermitLimit", "2"))
            .CreateClient();

        var confirmar = await client.PostAsJsonAsync("/api/auth/confirm-email", new { }, ct);
        var reenviar = await client.PostAsJsonAsync("/api/auth/confirm-email/resend", new { }, ct);
        var passouDoLimite = await client.PostAsJsonAsync("/api/auth/confirm-email", new { }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, confirmar.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reenviar.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, passouDoLimite.StatusCode);
    }
}
