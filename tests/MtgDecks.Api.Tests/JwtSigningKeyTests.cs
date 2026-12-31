using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MtgDecks.Api.Tests;

/// <summary>A chave de assinatura do token (ADR 0010) vem só de user-secrets ou variável de ambiente.</summary>
public class JwtSigningKeyTests
{
    [Fact]
    public void Fora_de_Development_e_Testing_a_API_nao_sobe_sem_chave()
    {
        using var factory = new ProductionFactory(signingKey: null);

        var erro = Assert.ThrowsAny<Exception>(() => factory.Services);

        Assert.Contains("Jwt:SigningKey", Mensagens(erro), StringComparison.Ordinal);
    }

    [Fact]
    public void Chave_com_menos_de_256_bits_impede_a_API_de_subir()
    {
        using var factory = new ProductionFactory(Convert.ToBase64String(new byte[31]));

        var erro = Assert.ThrowsAny<Exception>(() => factory.Services);

        Assert.Contains("o mínimo é 256", Mensagens(erro), StringComparison.Ordinal);
    }

    [Fact]
    public void Chave_que_nao_e_Base64_impede_a_API_de_subir()
    {
        using var factory = new ProductionFactory("isto não é base64!");

        var erro = Assert.ThrowsAny<Exception>(() => factory.Services);

        Assert.Contains("Base64", Mensagens(erro), StringComparison.Ordinal);
    }

    [Fact]
    public void Com_chave_de_256_bits_a_API_sobe_fora_de_Development()
    {
        using var factory = new ProductionFactory(Convert.ToBase64String(new byte[32]));

        Assert.NotNull(factory.Services);
    }

    /// <summary>A mensagem do erro e das internas (a subida da API pode embrulhar a exceção original).</summary>
    private static string Mensagens(Exception erro)
    {
        var mensagens = new List<string>();
        for (Exception? e = erro; e is not null; e = e.InnerException)
        {
            mensagens.Add(e.Message);
        }
        return string.Join(" | ", mensagens);
    }

    private sealed class ProductionFactory(string? signingKey) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:MtgDecks", "Server=localhost;Database=mtgdecks_tests;User=test");
            // E-mail configurado (ADR 0013), para o teste falhar só pela chave.
            builder.UseSetting("Email:Mode", "Smtp");
            builder.UseSetting("Email:From", "nao-responda@exemplo.com");
            builder.UseSetting("Email:Smtp:Host", "smtp.exemplo.com");
            if (signingKey is not null)
            {
                builder.UseSetting("Jwt:SigningKey", signingKey);
            }
        }
    }
}
