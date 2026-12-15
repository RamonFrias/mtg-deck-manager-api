using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

namespace MtgDecks.Api.Hosting;

/// <summary>Configuração para rodar atrás do proxy reverso em produção (ADR 0011).</summary>
internal static class DeployExtensions
{
    /// <summary>
    /// Lê X-Forwarded-For e X-Forwarded-Proto, mas só quando a requisição vem do proxy. Os IPs e redes confiáveis
    /// ficam na configuração (<c>ForwardedHeaders:KnownProxies</c> e <c>ForwardedHeaders:KnownNetworks</c>).
    /// Sem nada configurado, vale o padrão do ASP.NET Core: só o loopback é confiável.
    /// </summary>
    /// <remarks>
    /// Sem isso, o limite de requisições por IP (ADR 0007) enxerga todo mundo com o IP do proxy, e a API acha que a
    /// requisição chegou por HTTP. Confiar no cabeçalho vindo de qualquer IP seria pior: qualquer um escolheria o
    /// próprio IP e fugiria do limite.
    /// </remarks>
    public static IServiceCollection AddReverseProxySupport(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("ForwardedHeaders");
        var proxies = section.GetSection("KnownProxies").Get<string[]>() ?? [];
        var networks = section.GetSection("KnownNetworks").Get<string[]>() ?? [];

        // Lido agora, e não na primeira requisição: configuração errada derruba a API na subida, não em produção.
        var knownProxies = proxies
            .Select(value => IPAddress.TryParse(value.Trim(), out var ip) ? ip : throw InvalidSetting("KnownProxies", value, "um IP"))
            .ToArray();
        var knownNetworks = networks
            .Select(value => System.Net.IPNetwork.TryParse(value.Trim(), out var network)
                ? network
                : throw InvalidSetting("KnownNetworks", value, "uma rede CIDR (ex.: 172.30.10.0/24)"))
            .ToArray();

        return services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Um proxy só (o Caddy): vale o último IP da lista, o que ele mesmo viu. Os anteriores vêm do cliente.
            options.ForwardLimit = 1;

            if (knownProxies.Length > 0 || knownNetworks.Length > 0)
            {
                // A configuração substitui o padrão (loopback), para a lista confiável ser exatamente a configurada.
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();
                foreach (var proxy in knownProxies)
                {
                    options.KnownProxies.Add(proxy);
                }
                foreach (var network in knownNetworks)
                {
                    options.KnownIPNetworks.Add(network);
                }
            }
        });
    }

    /// <summary>
    /// Guarda as chaves que protegem o cookie de sessão numa pasta persistente (<c>DataProtection:KeysPath</c>).
    /// No container, sem isso, as chaves somem a cada nova versão e todo mundo é deslogado.
    /// </summary>
    public static IServiceCollection AddPersistentDataProtection(this IServiceCollection services, IConfiguration configuration)
    {
        // Nome fixo: sem ele, o nome vem da pasta da aplicação, e mudar a pasta invalidaria as chaves.
        var dataProtection = services.AddDataProtection().SetApplicationName("mtgdecks");

        var keysPath = configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }
        // Sem a configuração, vale o padrão do ASP.NET Core (pasta do usuário), suficiente fora do container.
        return services;
    }

    private static InvalidOperationException InvalidSetting(string key, string value, string expected) => new(
        $"ForwardedHeaders:{key} tem o valor '{value}', que não é {expected}. Confira o .env do deploy (ADR 0011).");
}
