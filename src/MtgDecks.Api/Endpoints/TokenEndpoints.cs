using Microsoft.AspNetCore.Http.HttpResults;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Api.Endpoints;

/// <summary>
/// Autenticação por token para o app mobile (ADR 0010), ao lado do cookie do web: access token JWT curto, enviado
/// em "Authorization: Bearer", e refresh token opaco, trocado a cada uso.
/// </summary>
internal static class TokenEndpoints
{
    public const string RefreshFailedDetail = "A sessão expirou ou não vale mais. Entre de novo com nome de usuário e senha.";

    public sealed record TokenRequest(string? UserName, string? Password);

    public sealed record RefreshTokenRequest(string? RefreshToken);

    /// <summary>Formato do <c>AccessTokenResponse</c> do Identity. <c>expiresIn</c> em segundos, para o app não depender do relógio do aparelho.</summary>
    public sealed record TokenResponse(string TokenType, string AccessToken, long ExpiresIn, string RefreshToken);

    public static IEndpointRouteBuilder MapTokenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Autenticação");

        group.MapPost("/token", IssueAsync)
            .RequireRateLimiting(AuthEndpoints.RateLimitPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithName("IssueToken")
            .WithSummary("Entra com nome de usuário e senha e recebe access token e refresh token (app mobile).")
            .WithDescription("As mesmas regras do login por cookie: 5 tentativas erradas bloqueiam a conta por 5 minutos, e a resposta de erro é igual para usuário inexistente, senha errada e conta bloqueada. Senha certa com o e-mail ainda não confirmado responde 403 com code \"email_not_confirmed\". Use o accessToken no cabeçalho Authorization: Bearer; ele vale por expiresIn segundos.");

        group.MapPost("/token/refresh", RefreshAsync)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("RefreshToken")
            .WithSummary("Troca o refresh token por um par novo.")
            .WithDescription("Cada refresh token vale uma vez: guarde o novo. Usar de novo um refresh token já trocado encerra a sessão em todos os tokens dela (sinal de roubo), e o app precisa pedir usuário e senha.");

        group.MapPost("/token/revoke", RevokeAsync)
            .WithName("RevokeToken")
            .WithSummary("Sai da conta no app: invalida o refresh token e os que vieram dele.")
            .WithDescription("Responde 204 mesmo se o token não existir. O access token continua valendo até expirar.");

        return app;
    }

    private static async Task<Results<Ok<TokenResponse>, ValidationProblem, ProblemHttpResult>> IssueAsync(
        TokenRequest request, TokenService tokens, HttpResponse response, CancellationToken cancellationToken)
    {
        if (AuthEndpoints.ValidateCredentials(request.UserName, request.Password) is { } invalid)
        {
            return invalid;
        }

        var result = await tokens.IssueAsync(request.UserName, request.Password, cancellationToken);
        return result.Status switch
        {
            CredentialStatus.Valid => Issued(result.Pair!, response),
            CredentialStatus.EmailNotConfirmed => AuthEndpoints.EmailNotConfirmed(),
            _ => AuthEndpoints.LoginFailed(),
        };
    }

    private static async Task<Results<Ok<TokenResponse>, ValidationProblem, ProblemHttpResult>> RefreshAsync(
        RefreshTokenRequest request, TokenService tokens, HttpResponse response, CancellationToken cancellationToken)
    {
        if (RequireRefreshToken(request) is { } invalid)
        {
            return invalid;
        }

        var pair = await tokens.RefreshAsync(request.RefreshToken, cancellationToken);
        return pair is null
            // Um motivo só para token desconhecido, expirado, revogado ou reusado: o app sempre faz a mesma coisa.
            ? TypedResults.Problem(title: "Sessão encerrada.", detail: RefreshFailedDetail, statusCode: StatusCodes.Status401Unauthorized)
            : Issued(pair, response);
    }

    private static async Task<Results<NoContent, ValidationProblem>> RevokeAsync(
        RefreshTokenRequest request, TokenService tokens, CancellationToken cancellationToken)
    {
        if (RequireRefreshToken(request) is { } invalid)
        {
            return invalid;
        }

        await tokens.RevokeAsync(request.RefreshToken, cancellationToken);
        return TypedResults.NoContent();
    }

    private static ValidationProblem? RequireRefreshToken(RefreshTokenRequest request) =>
        string.IsNullOrEmpty(request.RefreshToken)
            ? TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["refreshToken"] = ["Informe o refresh token."] },
                title: "Dados inválidos.")
            : null;

    private static Ok<TokenResponse> Issued(TokenPair pair, HttpResponse response)
    {
        // Resposta com credencial não fica em cache de proxy nem do aparelho (RFC 6749, seção 5.1).
        response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new TokenResponse(
            "Bearer", pair.AccessToken, (long)pair.AccessTokenLifetime.TotalSeconds, pair.RefreshToken));
    }
}
