using System.Globalization;
using System.Security.Cryptography;

namespace MtgDecks.Domain.Users;

/// <summary>
/// Código de confirmação de e-mail pendente de um usuário (ADR 0013): 6 dígitos, válido por 15 minutos, com no
/// máximo 5 tentativas. Cada usuário tem no máximo um código; um código novo substitui o anterior. O código em si
/// nunca é guardado: a entidade carrega só o hash, calculado pela Infrastructure.
/// </summary>
public sealed class EmailConfirmationCode
{
    public const int CodeLength = 6;

    /// <summary>Tentativas por código. A 5ª errada invalida o código: só um código novo serve depois disso.</summary>
    public const int MaxAttempts = 5;

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>Intervalo mínimo entre dois envios para o mesmo usuário.</summary>
    public static readonly TimeSpan ResendInterval = TimeSpan.FromSeconds(60);

    private static readonly int s_codeSpace = (int)Math.Pow(10, CodeLength);

    private EmailConfirmationCode()
    {
    }

    public Guid UserId { get; private set; }

    public byte[] CodeHash { get; private set; } = [];

    public DateTimeOffset SentAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>Tentativas já feitas com este código (contadas antes de comparar, para tentativas simultâneas não se perderem).</summary>
    public int Attempts { get; private set; }

    /// <summary>
    /// Um código novo de <see cref="CodeLength"/> dígitos, com zeros à esquerda. O <see cref="RandomNumberGenerator"/>
    /// sorteia sem viés no intervalo (diferente de <c>bytes % 1000000</c>, que favorece os números pequenos).
    /// </summary>
    public static string NewCode() =>
        RandomNumberGenerator.GetInt32(s_codeSpace).ToString(new string('0', CodeLength), CultureInfo.InvariantCulture);

    /// <summary>Remove os espaços das pontas (comum ao copiar do e-mail).</summary>
    public static string Normalize(string? code) => (code ?? string.Empty).Trim();

    /// <summary>Exatamente <see cref="CodeLength"/> dígitos de 0 a 9. Código fora do formato nem chega a ser conferido.</summary>
    public static bool IsWellFormed(string code) => code.Length == CodeLength && code.All(char.IsAsciiDigit);

    /// <summary>Código recém-enviado: vale por <see cref="Lifetime"/> a partir de agora, sem tentativas.</summary>
    public static EmailConfirmationCode Issue(Guid userId, byte[] codeHash, DateTimeOffset now)
    {
        if (codeHash.Length == 0)
        {
            throw new ArgumentException("O hash do código é obrigatório.", nameof(codeHash));
        }

        return new EmailConfirmationCode
        {
            UserId = userId,
            CodeHash = codeHash,
            SentAt = now,
            ExpiresAt = now + Lifetime,
            Attempts = 0,
        };
    }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public bool HasAttemptsLeft => Attempts < MaxAttempts;

    /// <summary>Ainda dá para tentar: não expirou e não esgotou as tentativas.</summary>
    public bool CanBeChecked(DateTimeOffset now) => !IsExpired(now) && HasAttemptsLeft;

    /// <summary>Já passou o intervalo mínimo desde o último envio.</summary>
    public bool CanResend(DateTimeOffset now) => now >= SentAt + ResendInterval;
}
