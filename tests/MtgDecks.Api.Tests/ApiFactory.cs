using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MtgDecks.Application.Cards;
using MtgDecks.Application.Users;

namespace MtgDecks.Api.Tests;

/// <summary>Sobe a API em memória. A connection string é fictícia: os testes daqui não tocam no banco.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:MtgDecks", "Server=localhost;Database=mtgdecks_tests;User=test");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICardCatalog>();
            services.AddSingleton<ICardCatalog, FakeCardCatalog>();
            services.RemoveAll<IConfirmationCodeSender>();
            services.AddSingleton<IConfirmationCodeSender, FakeConfirmationCodeSender>();
        });
    }
}
