using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MtgDecks.Application.Cards;
using MtgDecks.Application.Decks;
using MtgDecks.Infrastructure.Identity;
using MtgDecks.Infrastructure.Persistence;
using MtgDecks.Infrastructure.Scryfall;

namespace MtgDecks.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "MtgDecks";
    public const string AuthCookieName = "mtgdecks.auth";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' não configurada. Rode " +
                $"dotnet user-secrets set \"ConnectionStrings:{ConnectionStringName}\" \"<connection string>\" " +
                "--project src/MtgDecks.Api (passo a passo no README).");

        services.AddDbContext<AppDbContext>(options => options.UseMySQL(connectionString));
        services.AddAccounts();
        services.AddScryfall(configuration);
        services.AddDecks();
        return services;
    }

    /// <summary>Casos de uso de deck (a Application não tem pacote de DI; o registro fica aqui).</summary>
    private static void AddDecks(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IDeckRepository, DeckRepository>();
        services.AddScoped<DeckCardResolver>();
        services.AddScoped<DeckInputValidator>();
        services.AddScoped<DeckViewBuilder>();
        services.AddScoped<CreateDeck>();
        services.AddScoped<UpdateDeck>();
        services.AddScoped<DeleteDeck>();
        services.AddScoped<GetDeck>();
        services.AddScoped<ListMyDecks>();
        services.AddScoped<ListPublicDecks>();
        services.AddScoped<ImportDeck>();
        services.AddScoped<ExportDeck>();
    }

    /// <summary>Catálogo de cartas pela Scryfall (skill scryfall): cache, limite de taxa e resiliência.</summary>
    private static void AddScryfall(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ScryfallRateGate>();
        services.AddSingleton<ScryfallCache>();
        services.AddTransient<ScryfallRateLimitHandler>();

        services
            .AddHttpClient<ICardCatalog, ScryfallCardCatalog>(client =>
            {
                client.BaseAddress = new Uri(configuration["Scryfall:BaseUrl"] ?? "https://api.scryfall.com/");
                client.DefaultRequestHeaders.UserAgent.ParseAdd("MtgDeckManager/1.0");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            // Ordem importa: a resiliência fica por fora, então cada nova tentativa também passa pelo limite de taxa.
            // Ela tenta de novo em 408, 429 (respeitando o Retry-After) e 5xx.
            .AddStandardResilienceHandler(options =>
            {
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(15);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
            });
        services.AddHttpClient<ICardCatalog, ScryfallCardCatalog>()
            .AddHttpMessageHandler<ScryfallRateLimitHandler>();
    }

    /// <summary>Identity com login por nome de usuário e cookie HttpOnly (ADR 0003), com as regras do ADR 0007.</summary>
    private static void AddAccounts(this IServiceCollection services)
    {
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddAuthorization();

        services
            .AddIdentityCore<AppUser>(options =>
            {
                // Qualquer caractere no nome (string vazia = sem restrição); tamanho e espaços: AccountRulesUserValidator.
                options.User.AllowedUserNameCharacters = string.Empty;
                options.User.RequireUniqueEmail = true;

                // Padrão do Identity, explícito porque é regra decidida (ADR 0007).
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Lockout.AllowedForNewUsers = true;

                options.SignIn.RequireConfirmedAccount = false;
                options.SignIn.RequireConfirmedEmail = false;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddErrorDescriber<PortugueseIdentityErrorDescriber>()
            .AddUserValidator<AccountRulesUserValidator>();

        // A regra de senha é a do Domain; o validador padrão do Identity só entende ASCII (ver AccountRulesPasswordValidator).
        services.RemoveAll<IPasswordValidator<AppUser>>();
        services.AddScoped<IPasswordValidator<AppUser>, AccountRulesPasswordValidator>();

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = AuthCookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromDays(14);
            options.SlidingExpiration = true;

            // API: sem login responde 401 e sem permissão 403, em vez de redirecionar para uma página de login.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        services.AddScoped<AccountService>();
    }
}
