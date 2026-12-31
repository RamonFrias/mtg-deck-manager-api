using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MtgDecks.Application.Cards;
using MtgDecks.Application.Users;
using MtgDecks.Api.Tests;
using MtgDecks.Infrastructure.Persistence;
using Testcontainers.MySql;

[assembly: AssemblyFixture(typeof(MySqlFixture))]

namespace MtgDecks.Api.Tests;

/// <summary>
/// Um MySQL 8.4 de verdade num container (precisa de Docker), compartilhado por todos os testes que usam banco.
/// As migrations rodam no início, então os testes também validam o SQL gerado para o MySQL.
/// Cada teste usa nomes únicos, por isso podem rodar em paralelo no mesmo banco.
/// </summary>
public sealed class MySqlFixture : IAsyncLifetime
{
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:8.4").Build();

    public DatabaseApiFactory Factory { get; private set; } = null!;

    /// <summary>Connection string do banco dos testes (usuário comum; a senha do root é a mesma, padrão do Testcontainers).</summary>
    public string ConnectionString => _mysql.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _mysql.StartAsync();
        Factory = new DatabaseApiFactory(_mysql.GetConnectionString());

        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _mysql.DisposeAsync();
    }

    /// <summary>Cliente com cookies próprios (um "navegador"). HTTPS porque o cookie de sessão é Secure.</summary>
    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
    });
}

public sealed class DatabaseApiFactory(string connectionString) : WebApplicationFactory<Program>
{
    /// <summary>Chave aleatória do JWT, gerada a cada execução; os testes a usam para montar tokens expirados.</summary>
    public byte[] SigningKey { get; } = RandomNumberGenerator.GetBytes(32);

    /// <summary>Códigos de confirmação de e-mail enviados (em memória; nada sai da API nos testes).</summary>
    public FakeConfirmationCodeSender Emails { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:MtgDecks", connectionString);
        builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(SigningKey));
        // Todos os testes saem do mesmo "IP"; o limite de requisições tem teste próprio.
        builder.UseSetting("RateLimiting:AuthPermitLimit", "100000");
        builder.UseSetting("RateLimiting:CardsPermitLimit", "100000");
        // Nunca chamar a Scryfall de verdade nem enviar e-mail nos testes.
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICardCatalog>();
            services.AddSingleton<ICardCatalog, FakeCardCatalog>();
            services.RemoveAll<IConfirmationCodeSender>();
            services.AddSingleton<IConfirmationCodeSender>(Emails);
        });
    }
}
