using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>
/// Cabeçalhos do proxy reverso (ADR 0011). O efeito observável do IP é o limite de requisições por IP do login;
/// o do esquema, o <c>Request.Scheme</c> que a API enxerga. Não precisa de banco: login vazio responde 400.
/// </summary>
public class ForwardedHeadersTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Proxy = "10.0.0.2";
    private const string ProxyNetwork = "172.30.10.0/24";

    [Fact]
    public async Task Ip_do_cabecalho_vale_quando_vem_do_proxy_confiavel()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = CreateClient(("ForwardedHeaders:KnownProxies:0", Proxy));

        // Limite de 1 por IP: dois clientes diferentes atrás do mesmo proxy não dividem o limite...
        var clienteA = await LoginAsync(client, remoteIp: Proxy, forwardedFor: "203.0.113.10", ct);
        var clienteB = await LoginAsync(client, remoteIp: Proxy, forwardedFor: "203.0.113.11", ct);
        // ...e o mesmo cliente de novo passa do limite.
        var clienteADeNovo = await LoginAsync(client, remoteIp: Proxy, forwardedFor: "203.0.113.10", ct);

        Assert.Equal(HttpStatusCode.BadRequest, clienteA.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, clienteB.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, clienteADeNovo.StatusCode);
    }

    [Fact]
    public async Task Ip_do_cabecalho_e_ignorado_quando_vem_de_outro_ip()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = CreateClient(("ForwardedHeaders:KnownProxies:0", Proxy));

        // Quem fala direto com a API não escolhe o próprio IP: trocar o cabeçalho não renova o limite.
        var primeira = await LoginAsync(client, remoteIp: "198.51.100.7", forwardedFor: "203.0.113.10", ct);
        var segunda = await LoginAsync(client, remoteIp: "198.51.100.7", forwardedFor: "203.0.113.11", ct);

        Assert.Equal(HttpStatusCode.BadRequest, primeira.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, segunda.StatusCode);
    }

    [Theory]
    [InlineData("172.30.10.5")]
    [InlineData("::ffff:172.30.10.5")] // o Kestrel do container escuta em IPv6 e vê o IPv4 nesse formato
    public async Task Rede_confiavel_vale_como_o_proxy(string remoteIp)
    {
        var ct = TestContext.Current.CancellationToken;
        var client = CreateClient(("ForwardedHeaders:KnownNetworks:0", ProxyNetwork));

        var response = await HealthAsync(client, remoteIp, forwardedFor: "203.0.113.10", forwardedProto: "https", ct);

        Assert.Equal("203.0.113.10", Header(response, SeenRemoteIp));
        Assert.Equal("https", Header(response, SeenScheme));
    }

    [Fact]
    public async Task Esquema_https_do_proxy_confiavel_e_respeitado()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = CreateClient(("ForwardedHeaders:KnownProxies:0", Proxy));

        var doProxy = await HealthAsync(client, Proxy, forwardedFor: "203.0.113.10", forwardedProto: "https", ct);
        var deOutroIp = await HealthAsync(client, "198.51.100.7", forwardedFor: "203.0.113.10", forwardedProto: "https", ct);

        Assert.Equal("https", Header(doProxy, SeenScheme));
        Assert.Equal("http", Header(deOutroIp, SeenScheme));
        Assert.Equal("198.51.100.7", Header(deOutroIp, SeenRemoteIp));
    }

    [Fact]
    public async Task So_o_ultimo_ip_da_lista_vale()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = CreateClient(("ForwardedHeaders:KnownProxies:0", Proxy));

        // O cliente pode mandar X-Forwarded-For forjado; o proxy acrescenta o IP real no fim.
        var response = await HealthAsync(client, Proxy, forwardedFor: "1.2.3.4, 203.0.113.10", forwardedProto: "https", ct);

        Assert.Equal("203.0.113.10", Header(response, SeenRemoteIp));
    }

    [Fact]
    public void Ip_invalido_na_configuracao_impede_a_subida()
    {
        var invalid = factory.WithWebHostBuilder(b => b.UseSetting("ForwardedHeaders:KnownProxies:0", "nao-e-um-ip"));

        var error = Assert.Throws<InvalidOperationException>(() => invalid.CreateClient());
        Assert.Contains("ForwardedHeaders:KnownProxies", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Chaves_de_sessao_ficam_na_pasta_configurada()
    {
        var keysPath = Path.Combine(Path.GetTempPath(), $"mtgdecks-chaves-{Guid.NewGuid():N}");
        try
        {
            using var configured = factory.WithWebHostBuilder(b => b.UseSetting("DataProtection:KeysPath", keysPath));

            configured.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste").Protect("x");

            Assert.NotEmpty(Directory.GetFiles(keysPath, "*.xml"));
        }
        finally
        {
            if (Directory.Exists(keysPath))
            {
                Directory.Delete(keysPath, recursive: true);
            }
        }
    }

    private const string FakeRemoteIp = "X-Teste-Ip-Remoto";
    private const string SeenRemoteIp = "X-Teste-Ip-Visto";
    private const string SeenScheme = "X-Teste-Esquema-Visto";

    private HttpClient CreateClient((string Key, string Value) setting) => factory
        .WithWebHostBuilder(b =>
        {
            b.UseSetting(setting.Key, setting.Value);
            b.UseSetting("RateLimiting:AuthPermitLimit", "1");
            b.ConfigureTestServices(services => services.AddTransient<IStartupFilter, FakeConnectionStartupFilter>());
        })
        .CreateClient();

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string remoteIp, string forwardedFor, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { }) };
        request.Headers.Add(FakeRemoteIp, remoteIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return client.SendAsync(request, ct);
    }

    private static Task<HttpResponseMessage> HealthAsync(
        HttpClient client, string remoteIp, string forwardedFor, string forwardedProto, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(FakeRemoteIp, remoteIp);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        return client.SendAsync(request, ct);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    /// <summary>
    /// O TestServer não tem conexão de verdade (o IP remoto é nulo). Este filtro roda antes da API: põe o IP
    /// remoto que o teste pediu e, quando a resposta começa, devolve o IP e o esquema que a API acabou vendo.
    /// </summary>
    private sealed class FakeConnectionStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(FakeRemoteIp, out var ip))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers[SeenRemoteIp] = context.Connection.RemoteIpAddress?.ToString();
                    context.Response.Headers[SeenScheme] = context.Request.Scheme;
                    return Task.CompletedTask;
                });
                await nextMiddleware(context);
            });
            next(app);
        };
    }
}
