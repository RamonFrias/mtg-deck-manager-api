namespace MtgDecks.Infrastructure.Identity;

/// <summary>
/// Refresh token do app mobile (ADR 0010). O valor entregue ao app nunca é gravado: o banco guarda só o SHA-256.
/// Cada troca marca o token como usado e cria outro na mesma família; usar de novo um token já trocado
/// (reuso, sinal de roubo) revoga a família inteira.
/// </summary>
public sealed class RefreshToken
{
    public const int HashLength = 32;

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid UserId { get; init; }

    /// <summary>Todos os tokens nascidos do mesmo login (/token) e das trocas seguintes.</summary>
    public Guid FamilyId { get; init; }

    /// <summary>SHA-256 do token entregue ao app.</summary>
    public byte[] TokenHash { get; init; } = [];

    /// <summary>SHA-256 do security stamp do usuário na emissão: se o stamp mudar (troca de senha), o token não vale mais.</summary>
    public byte[] StampHash { get; init; } = [];

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Quando foi trocado por um novo. Usado de novo depois disso = reuso.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
