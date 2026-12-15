using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MtgDecks.Infrastructure.Persistence;

namespace MtgDecks.Infrastructure.Identity;

/// <summary>Par de tokens entregue ao app mobile.</summary>
public sealed record TokenPair(string AccessToken, TimeSpan AccessTokenLifetime, string RefreshToken);

/// <summary>Resultado do login do app. <see cref="Pair"/> só vem quando <see cref="Status"/> é <see cref="CredentialStatus.Valid"/>.</summary>
public sealed record TokenIssueResult(CredentialStatus Status, TokenPair? Pair);

/// <summary>
/// Autenticação por token do app mobile (ADR 0010), ao lado do cookie do web: access token JWT curto e refresh
/// token opaco, guardado no banco só como hash, trocado a cada uso e com detecção de reuso.
/// </summary>
public sealed class TokenService(
    AccountService accounts,
    UserManager<AppUser> users,
    IUserClaimsPrincipalFactory<AppUser> principals,
    AppDbContext db,
    JwtSettings settings,
    TimeProvider clock)
{
    /// <summary>Claim com o hash do security stamp (o stamp em si não vai no JWT, que o app consegue ler).</summary>
    public const string StampClaim = "sst";

    private const int RefreshTokenBytes = 32;

    // Um token nosso tem 43 caracteres (32 bytes em Base64 URL); acima disso nem calcula hash.
    private const int RefreshTokenMaxLength = 128;

    private static readonly JsonWebTokenHandler s_handler = new();

    /// <summary>
    /// Login do app: confere usuário e senha com as mesmas proteções do login por cookie (inclusive a exigência de
    /// e-mail confirmado, ADR 0013) e abre uma família nova.
    /// </summary>
    public async Task<TokenIssueResult> IssueAsync(string? userName, string? password, CancellationToken cancellationToken)
    {
        var check = await accounts.CheckCredentialsAsync(userName, password);
        return check.User is { } user
            ? new TokenIssueResult(CredentialStatus.Valid, await CreatePairAsync(user, Guid.CreateVersion7(), cancellationToken))
            : new TokenIssueResult(check.Status, null);
    }

    /// <summary>
    /// Troca o refresh token por um par novo. Devolve null se o token não existe, expirou, foi revogado ou o
    /// security stamp do usuário mudou. Reuso de um token já trocado revoga a família inteira.
    /// </summary>
    public async Task<TokenPair?> RefreshAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        var stored = await FindAsync(refreshToken, cancellationToken);
        if (stored is null || await IsFamilyRevokedAsync(stored.FamilyId, cancellationToken))
        {
            return null;
        }

        if (stored.UsedAt is not null)
        {
            // Reuso: o token já foi trocado. Ou ele vazou, ou quem trocou antes foi um ladrão; nos dois casos,
            // ninguém da família continua logado e o app pede usuário e senha de novo.
            await RevokeFamilyAsync(stored.FamilyId, cancellationToken);
            return null;
        }

        var now = clock.GetUtcNow();
        if (stored.ExpiresAt <= now)
        {
            return null;
        }

        var user = await users.FindByIdAsync(stored.UserId.ToString());
        if (user is null || !CryptographicOperations.FixedTimeEquals(stored.StampHash, StampHash(user)))
        {
            // A senha (ou o security stamp) mudou depois da emissão.
            await RevokeFamilyAsync(stored.FamilyId, cancellationToken);
            return null;
        }

        // Marca como usado só se ainda não foi: de duas trocas simultâneas do mesmo token, só uma passa, e a outra
        // conta como reuso. Se a família for revogada no meio, o token novo nasce numa família revogada e não vale.
        // Numa transação com a gravação do token novo: se ela falhar, o antigo não fica gasto sem substituto.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), cancellationToken);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            await RevokeFamilyAsync(stored.FamilyId, cancellationToken);
            return null;
        }

        var pair = await CreatePairAsync(user, stored.FamilyId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return pair;
    }

    /// <summary>Logout do app: revoga a família do token. Token desconhecido não dá erro (não revela nada).</summary>
    public async Task RevokeAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (await FindAsync(refreshToken, cancellationToken) is { } stored)
        {
            await RevokeFamilyAsync(stored.FamilyId, cancellationToken);
        }
    }

    /// <summary>
    /// Revoga todos os refresh tokens do usuário. Gancho para a troca e a recuperação de senha (PR futuro): elas
    /// já mudam o security stamp, o que impede a troca dos tokens antigos; isto os marca como revogados de vez.
    /// </summary>
    public Task<int> RevokeAllAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }

    /// <summary>
    /// Confere um access token já validado (assinatura, validade, emissor e público) contra o banco: o usuário
    /// existe e o security stamp não mudou. Devolve o mesmo principal do login por cookie, para os endpoints
    /// lerem o usuário do mesmo jeito; null se o token não vale mais.
    /// </summary>
    public async Task<ClaimsPrincipal?> ValidateAccessTokenAsync(ClaimsPrincipal token)
    {
        var userId = token.FindFirstValue(JwtRegisteredClaimNames.Sub);
        var stamp = token.FindFirstValue(StampClaim);
        if (!Guid.TryParse(userId, out _) || stamp is null)
        {
            return null;
        }

        var user = await users.FindByIdAsync(userId);
        if (user is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stamp), Encoding.ASCII.GetBytes(Base64Url.EncodeToString(StampHash(user)))))
        {
            return null;
        }

        var principal = await principals.CreateAsync(user);
        var identity = (ClaimsIdentity)principal.Identity!;
        return new ClaimsPrincipal(new ClaimsIdentity(
            principal.Claims, JwtBearerDefaults.AuthenticationScheme, identity.NameClaimType, identity.RoleClaimType));
    }

    private async Task<TokenPair> CreatePairAsync(AppUser user, Guid familyId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var stampHash = StampHash(user);

        var accessToken = s_handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = (now + settings.AccessTokenLifetime).UtcDateTime,
            SigningCredentials = new SigningCredentials(settings.SigningKey, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(),
                [JwtRegisteredClaimNames.Name] = user.UserName!,
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString(),
                [StampClaim] = Base64Url.EncodeToString(stampHash),
            },
        });

        var refreshToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RefreshTokenBytes));
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            FamilyId = familyId,
            TokenHash = Hash(refreshToken),
            StampHash = stampHash,
            CreatedAt = now,
            ExpiresAt = now + settings.RefreshTokenLifetime,
        });
        await db.SaveChangesAsync(cancellationToken);

        return new TokenPair(accessToken, settings.AccessTokenLifetime, refreshToken);
    }

    private async Task<RefreshToken?> FindAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(refreshToken) || refreshToken.Length > RefreshTokenMaxLength)
        {
            return null;
        }

        var hash = Hash(refreshToken);
        return await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
    }

    // Família revogada = algum token dela revogado. Assim, um token criado numa troca que correu em paralelo com
    // a revogação (e por isso escapou do UPDATE) também não vale.
    private Task<bool> IsFamilyRevokedAsync(Guid familyId, CancellationToken cancellationToken) =>
        db.RefreshTokens.AnyAsync(t => t.FamilyId == familyId && t.RevokedAt != null, cancellationToken);

    private Task<int> RevokeFamilyAsync(Guid familyId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), cancellationToken);
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private static byte[] StampHash(AppUser user) => Hash(user.SecurityStamp ?? string.Empty);
}
