using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MtgDecks.Infrastructure.Identity;
using MtgDecks.Infrastructure.Persistence;
using MtgDecks.Infrastructure.Scryfall;

namespace MtgDecks.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "MtgDecks";
    public const string AuthCookieName = "mtgdecks.auth";

    /// <summary>Esquema padrão: escolhe entre o cookie (web) e o Bearer (mobile) pelo cabeçalho Authorization (ADR 0010).</summary>
    public const string CookieOrBearerScheme = "CookieOuBearer";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' não configurada. Rode " +
                $"dotnet user-secrets set \"ConnectionStrings:{ConnectionStringName}\" \"<connection string>\" " +
                "--project src/MtgDecks.Api (passo a passo no README).");

        services.AddDbContext<AppDbContext>(options => options.UseMySQL(connectionString));
        services.AddAccounts(JwtSettings.FromConfiguration(configuration, environment));
        return services;
    }

    /// <summary>
    /// Identity com login por nome de usuário e cookie HttpOnly (ADR 0003), com as regras do ADR 0007, e token JWT
    /// com refresh token para o app mobile (ADR 0010).
    /// </summary>
    private static void AddAccounts(this IServiceCollection services, JwtSettings jwt)
    {
        services
            .AddAuthentication(CookieOrBearerScheme)
            .AddPolicyScheme(CookieOrBearerScheme, "Cookie ou Bearer", options => options.ForwardDefaultSelector = SelectScheme)
            .AddJwtBearer(options => ConfigureBearer(options, jwt))
            .AddIdentityCookies();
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

        services.AddSingleton(jwt);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AccountService>();
        services.AddScoped<TokenService>();
    }

    // Com "Authorization: Bearer ..." vale só o token: a requisição não lê nem renova o cookie, e a falta de login
    // responde 401 com WWW-Authenticate. Sem o cabeçalho, vale o cookie do web.
    private static string SelectScheme(HttpContext context) =>
        context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? JwtBearerDefaults.AuthenticationScheme
            : IdentityConstants.ApplicationScheme;

    private static void ConfigureBearer(JwtBearerOptions options, JwtSettings jwt)
    {
        // As claims ficam com os nomes do JWT (sub, name); o principal final vem do TokenService, igual ao do cookie.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = jwt.SigningKey,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            NameClaimType = JwtRegisteredClaimNames.Name,
            // O padrão é 5 minutos, um terço da vida do token. Quem emite e quem valida é a própria API.
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        options.Events = new JwtBearerEvents
        {
            // Assinatura e validade conferidas: falta ver se o usuário existe e se o security stamp não mudou.
            OnTokenValidated = async context =>
            {
                var tokens = context.HttpContext.RequestServices.GetRequiredService<TokenService>();
                var principal = await tokens.ValidateAccessTokenAsync(context.Principal!);
                if (principal is null)
                {
                    context.Fail("O token não vale mais (conta removida ou senha alterada).");
                    return;
                }
                context.Principal = principal;
            },
        };
    }
}
