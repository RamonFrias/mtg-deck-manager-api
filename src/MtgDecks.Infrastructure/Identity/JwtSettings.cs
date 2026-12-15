using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace MtgDecks.Infrastructure.Identity;

/// <summary>
/// Configuração do token do app mobile (ADR 0010), lida da seção <c>Jwt</c>. A chave de assinatura vem só de
/// user-secrets ou variável de ambiente (<c>Jwt:SigningKey</c>, em Base64, com no mínimo 256 bits).
/// </summary>
public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public const string SigningKeyName = SectionName + ":SigningKey";
    public const int MinimumKeyBytes = 32;

    public required string Issuer { get; init; }
    public required string Audience { get; init; }
    public required TimeSpan AccessTokenLifetime { get; init; }
    public required TimeSpan RefreshTokenLifetime { get; init; }
    public required SymmetricSecurityKey SigningKey { get; init; }

    /// <summary>
    /// Lê a configuração. Sem chave, a API não sobe, exceto em Development e Testing: lá uma chave aleatória vale
    /// até a API reiniciar (os access tokens emitidos antes deixam de valer; os refresh tokens, que ficam no banco,
    /// continuam valendo).
    /// </summary>
    public static JwtSettings FromConfiguration(IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection(SectionName);
        return new JwtSettings
        {
            Issuer = section["Issuer"] is { Length: > 0 } issuer ? issuer : "mtg-deck-manager-api",
            Audience = section["Audience"] is { Length: > 0 } audience ? audience : "mtg-deck-manager-mobile",
            AccessTokenLifetime = TimeSpan.FromMinutes(Positive(section, "AccessTokenMinutes", 15)),
            RefreshTokenLifetime = TimeSpan.FromDays(Positive(section, "RefreshTokenDays", 30)),
            SigningKey = new SymmetricSecurityKey(ReadKey(section["SigningKey"], environment)),
        };
    }

    private static int Positive(IConfigurationSection section, string key, int defaultValue)
    {
        var value = section.GetValue(key, defaultValue);
        return value > 0
            ? value
            : throw new InvalidOperationException($"{SectionName}:{key} precisa ser maior que zero (veio {value}).");
    }

    private static byte[] ReadKey(string? value, IHostEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
            {
                return RandomNumberGenerator.GetBytes(MinimumKeyBytes);
            }
            throw new InvalidOperationException(
                $"Chave de assinatura do token ({SigningKeyName}) não configurada. Defina-a por variável de ambiente " +
                "(Jwt__SigningKey) ou user-secrets, em Base64, com no mínimo 256 bits (passo a passo no README).");
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(value.Trim());
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{SigningKeyName} precisa estar em Base64 (passo a passo no README).");
        }

        return key.Length >= MinimumKeyBytes
            ? key
            : throw new InvalidOperationException(
                $"{SigningKeyName} tem {key.Length * 8} bits; o mínimo é {MinimumKeyBytes * 8} (passo a passo no README).");
    }
}
