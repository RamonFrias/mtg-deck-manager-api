using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Api.Endpoints;

/// <summary>
/// Cadastro, confirmação de e-mail, login, logout e usuário logado (ADR 0003, 0007 e 0013). A sessão do web é o cookie HttpOnly; o token do app
/// mobile fica em <see cref="TokenEndpoints"/> (ADR 0010).
/// </summary>
internal static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public const string LoginFailedDetail =
        "Nome de usuário ou senha inválidos. Depois de 5 tentativas erradas, a conta fica bloqueada por 5 minutos.";

    /// <summary>Extensão <c>code</c> do 403 de login e token com o e-mail não confirmado: o cliente mostra a tela do código.</summary>
    public const string EmailNotConfirmedCode = "email_not_confirmed";

    public const string EmailNotConfirmedTitle = "Confirme seu e-mail para entrar.";

    /// <summary>Uma mensagem só para código errado, expirado ou esgotado, usuário inexistente e conta já confirmada.</summary>
    public const string InvalidCodeMessage = "Código inválido ou expirado. Peça um novo código.";

    private const string CodeField = "code";

    public sealed record RegisterRequest(string? UserName, string? Email, string? Password);

    public sealed record LoginRequest(string? UserName, string? Password, bool RememberMe = false);

    public sealed record ConfirmEmailRequest(string? UserName, string? Code);

    public sealed record ResendConfirmationRequest(string? UserName);

    public sealed record UserResponse(Guid Id, string UserName, string Email, bool EmailConfirmed);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Autenticação");

        group.MapPost("/register", RegisterAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("Register")
            .WithSummary("Cria a conta e envia o código de confirmação para o e-mail.")
            .WithDescription("Nome de usuário até 50 caracteres (qualquer caractere, sem diferenciar maiúsculas), e-mail único e senha com 8 ou mais caracteres, maiúscula, minúscula, número e caractere especial. A conta nasce com emailConfirmed false e não abre sessão: ela só entra depois de POST /api/auth/confirm-email.");

        group.MapPost("/confirm-email", ConfirmEmailAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("ConfirmEmail")
            .WithSummary("Confirma o e-mail com o código de 6 dígitos e já entra (sessão por cookie).")
            .WithDescription("O código vale por 15 minutos e aceita 5 tentativas; na 5ª errada ele deixa de valer. Código errado, expirado ou esgotado, usuário inexistente e conta já confirmada têm a mesma resposta (400 em errors.code). A sessão é como a do login sem rememberMe.");

        group.MapPost("/confirm-email/resend", ResendConfirmationAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("ResendConfirmationEmail")
            .WithSummary("Envia um código novo, que invalida o anterior.")
            .WithDescription("Responde 202 sempre, sem dizer se a conta existe. O código só é enviado se a conta existe, ainda não foi confirmada e já passaram 60 segundos desde o último envio.");

        group.MapPost("/login", LoginAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("Login")
            .WithSummary("Entra com nome de usuário e senha.")
            .WithDescription("5 tentativas erradas bloqueiam a conta por 5 minutos. Com rememberMe, o cookie sobrevive ao fechamento do navegador. Senha certa com o e-mail ainda não confirmado responde 403 com code \"email_not_confirmed\".");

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

    /// <summary>Limite de requisições por IP nas rotas de cadastro, login, token e confirmação de e-mail (padrão: 10 por minuto).</summary>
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
        RegisterRequest request, AccountService accounts, CancellationToken cancellationToken)
    {
        var result = await accounts.RegisterAsync(request.UserName, request.Email, request.Password, cancellationToken);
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
        return result.Status switch
        {
            CredentialStatus.Valid => TypedResults.Ok(ToResponse(result.Account!)),
            CredentialStatus.EmailNotConfirmed => EmailNotConfirmed(),
            _ => LoginFailed(),
        };
    }

    private static async Task<Results<Ok<UserResponse>, ValidationProblem>> ConfirmEmailAsync(
        ConfirmEmailRequest request, AccountService accounts, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.UserName))
        {
            errors[AccountService.UserNameField] = ["Informe o nome de usuário."];
        }
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            errors[CodeField] = ["Informe o código."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors, title: "Dados de confirmação inválidos.");
        }

        var account = await accounts.ConfirmEmailAsync(request.UserName, request.Code, cancellationToken);
        return account is null
            ? TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [CodeField] = [InvalidCodeMessage] },
                title: "Não foi possível confirmar o e-mail.")
            : TypedResults.Ok(ToResponse(account));
    }

    private static async Task<Results<Accepted, ValidationProblem>> ResendConfirmationAsync(
        ResendConfirmationRequest request, AccountService accounts, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.UserName))
        {
            return TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { [AccountService.UserNameField] = ["Informe o nome de usuário."] },
                title: "Dados inválidos.");
        }

        await accounts.ResendConfirmationAsync(request.UserName, cancellationToken);
        return TypedResults.Accepted((string?)null);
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

    /// <summary>
    /// Senha certa, e-mail não confirmado (login e token, ADR 0013). Só chega aqui quem acertou a senha, então dizer
    /// o motivo não revela nada a terceiros.
    /// </summary>
    internal static ProblemHttpResult EmailNotConfirmed() => TypedResults.Problem(
        title: EmailNotConfirmedTitle,
        detail: "Digite o código de 6 dígitos que enviamos para o seu e-mail ou peça um novo.",
        statusCode: StatusCodes.Status403Forbidden,
        extensions: new Dictionary<string, object?> { ["code"] = EmailNotConfirmedCode });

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

    private static UserResponse ToResponse(AccountInfo account) => new(account.Id, account.UserName, account.Email, account.EmailConfirmed);
}
