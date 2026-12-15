using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Api.Endpoints;

/// <summary>
/// Cadastro, login, logout e usuário logado (ADR 0003 e 0007). A sessão do web é o cookie HttpOnly; o token do app
/// mobile fica em <see cref="TokenEndpoints"/> (ADR 0010).
/// </summary>
internal static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public const string LoginFailedDetail =
        "Nome de usuário ou senha inválidos. Depois de 5 tentativas erradas, a conta fica bloqueada por 5 minutos.";

    public sealed record RegisterRequest(string? UserName, string? Email, string? Password);

    public sealed record LoginRequest(string? UserName, string? Password, bool RememberMe = false);

    public sealed record UserResponse(Guid Id, string UserName, string Email);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Autenticação");

        group.MapPost("/register", RegisterAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("Register")
            .WithSummary("Cria a conta e já faz login.")
            .WithDescription("Nome de usuário até 50 caracteres (qualquer caractere, sem diferenciar maiúsculas), e-mail único e senha com 8 ou mais caracteres, maiúscula, minúscula, número e caractere especial.");

        group.MapPost("/login", LoginAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("Login")
            .WithSummary("Entra com nome de usuário e senha.")
            .WithDescription("5 tentativas erradas bloqueiam a conta por 5 minutos. Com rememberMe, o cookie sobrevive ao fechamento do navegador.");

        group.MapPost("/logout", LogoutAsync)
            .WithName("Logout")
            .WithSummary("Sai da conta. Responde 204 mesmo se já não houver sessão.");

        group.MapGet("/me", GetCurrentAsync)
            .RequireAuthorization()
            .WithName("CurrentUser")
            .WithSummary("Devolve o usuário logado.")
            .WithDescription("Aceita o cookie de sessão (web) ou o cabeçalho Authorization: Bearer <accessToken> (app mobile).");

        return app;
    }

    /// <summary>Limite de requisições por IP nas rotas de cadastro e login (padrão: 10 por minuto).</summary>
    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimiting:AuthPermitLimit", 10);

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "desconhecido",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }
                return ValueTask.CompletedTask; // o corpo em ProblemDetails vem do UseStatusCodePages
            };
        });
    }

    private static async Task<Results<Created<UserResponse>, ValidationProblem, Conflict<HttpValidationProblemDetails>>> RegisterAsync(
        RegisterRequest request, AccountService accounts)
    {
        var result = await accounts.RegisterAsync(request.UserName, request.Email, request.Password);
        if (result.Account is { } account)
        {
            return TypedResults.Created("/api/auth/me", ToResponse(account));
        }

        var errors = result.Errors.ToDictionary(e => e.Key, e => e.Value);
        return result.IsConflict
            ? TypedResults.Conflict(new HttpValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Nome de usuário ou e-mail já em uso.",
            })
            : TypedResults.ValidationProblem(errors, title: "Dados de cadastro inválidos.");
    }

    private static async Task<Results<Ok<UserResponse>, ValidationProblem, ProblemHttpResult>> LoginAsync(
        LoginRequest request, AccountService accounts)
    {
        if (ValidateCredentials(request.UserName, request.Password) is { } invalid)
        {
            return invalid;
        }

        var result = await accounts.LoginAsync(request.UserName, request.Password, request.RememberMe);
        return result.Account is { } account ? TypedResults.Ok(ToResponse(account)) : LoginFailed();
    }

    /// <summary>Usuário e senha preenchidos (login por cookie e token do app); null se estiverem.</summary>
    internal static ValidationProblem? ValidateCredentials(string? userName, string? password)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(userName))
        {
            errors[AccountService.UserNameField] = ["Informe o nome de usuário."];
        }
        if (string.IsNullOrEmpty(password))
        {
            errors[AccountService.PasswordField] = ["Informe a senha."];
        }
        return errors.Count > 0 ? TypedResults.ValidationProblem(errors, title: "Dados de login inválidos.") : null;
    }

    /// <summary>
    /// A mesma resposta para usuário inexistente, senha errada e conta bloqueada: dizer "bloqueada" revelaria que o
    /// nome existe (ADR 0007). O texto avisa do bloqueio para quem errou de verdade.
    /// </summary>
    internal static ProblemHttpResult LoginFailed() => TypedResults.Problem(
        title: "Não foi possível entrar.",
        detail: LoginFailedDetail,
        statusCode: StatusCodes.Status401Unauthorized);

    private static async Task<NoContent> LogoutAsync(AccountService accounts)
    {
        await accounts.LogoutAsync();
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<UserResponse>, UnauthorizedHttpResult>> GetCurrentAsync(
        ClaimsPrincipal user, AccountService accounts)
    {
        var account = await accounts.GetCurrentAsync(user);
        return account is null ? TypedResults.Unauthorized() : TypedResults.Ok(ToResponse(account));
    }

    private static UserResponse ToResponse(AccountInfo account) => new(account.Id, account.UserName, account.Email);
}
