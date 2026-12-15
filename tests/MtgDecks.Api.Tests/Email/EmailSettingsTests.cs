using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using MtgDecks.Infrastructure.Email;

namespace MtgDecks.Api.Tests.Email;

/// <summary>Configuração do e-mail (ADR 0013): fora de Development, ausente ou inválida impede a API de subir.</summary>
public class EmailSettingsTests
{
    private static readonly string s_raiz = Path.Combine(Path.GetTempPath(), "mtgdecks-raiz");

    private static EmailSettings Ler(string ambiente, params (string Chave, string Valor)[] valores)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(valores.Select(v => KeyValuePair.Create(v.Chave, (string?)v.Valor)))
            .Build();
        var environment = new HostingEnvironment { EnvironmentName = ambiente, ContentRootPath = s_raiz };
        return EmailSettings.FromConfiguration(configuration, environment);
    }

    private static readonly (string, string)[] s_smtpCompleto =
    [
        ("Email:Mode", "Smtp"),
        ("Email:From", "MTG Deck Manager <nao-responda@exemplo.com>"),
        ("Email:Smtp:Host", "smtp.exemplo.com"),
    ];

    [Fact]
    public void Em_Development_sem_configuracao_grava_na_pasta_emails_e_escreve_o_codigo_no_log()
    {
        var settings = Ler(Environments.Development);

        Assert.Equal(EmailMode.Arquivo, settings.Mode);
        Assert.Equal(Path.Combine(s_raiz, "emails"), settings.PickupDirectory);
        Assert.Equal("nao-responda@localhost", settings.From.Address);
        Assert.True(settings.LogCodes);
    }

    [Fact]
    public void Em_Testing_sem_configuracao_usa_o_modo_Arquivo_sem_codigo_no_log()
    {
        var settings = Ler("Testing");

        Assert.Equal(EmailMode.Arquivo, settings.Mode);
        Assert.False(settings.LogCodes);
    }

    [Fact]
    public void Modo_Arquivo_fora_de_Development_nunca_escreve_o_codigo_no_log()
    {
        var settings = Ler(Environments.Production, ("Email:Mode", "arquivo"), ("Email:From", "nao-responda@exemplo.com"), ("Email:PickupDirectory", s_raiz));

        Assert.Equal(EmailMode.Arquivo, settings.Mode);
        Assert.Equal(s_raiz, settings.PickupDirectory);
        Assert.False(settings.LogCodes);
    }

    [Fact]
    public void Smtp_completo_usa_porta_587_e_STARTTLS_por_padrao()
    {
        var settings = Ler(Environments.Production, s_smtpCompleto);

        Assert.Equal(EmailMode.Smtp, settings.Mode);
        Assert.Equal("smtp.exemplo.com", settings.Smtp!.Host);
        Assert.Equal(587, settings.Smtp.Port);
        Assert.True(settings.Smtp.UseStartTls);
        Assert.Equal(SmtpSecurity.StartTls, settings.Smtp.Security);
        Assert.Null(settings.Smtp.UserName);
        Assert.False(settings.LogCodes);
    }

    [Fact]
    public void Smtp_com_usuario_e_senha()
    {
        var settings = Ler(Environments.Production,
            [.. s_smtpCompleto, ("Email:Smtp:Port", "465"), ("Email:Smtp:UseStartTls", "false"), ("Email:Smtp:UserName", "usuario"), ("Email:Smtp:Password", "senha-ficticia")]);

        Assert.Equal(465, settings.Smtp!.Port);
        Assert.False(settings.Smtp.UseStartTls);
        Assert.Equal(SmtpSecurity.Tls, settings.Smtp.Security);
        Assert.Equal("usuario", settings.Smtp.UserName);
        Assert.Equal("senha-ficticia", settings.Smtp.Password);
    }

    [Fact]
    public void Smtp_sem_TLS_fora_da_porta_465_nao_sobe_fora_de_Development()
    {
        var erro = Assert.Throws<InvalidOperationException>(() => Ler(Environments.Production, [.. s_smtpCompleto, ("Email:Smtp:UseStartTls", "false")]));

        Assert.Contains("sem TLS", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Smtp_sem_TLS_e_aceito_em_Development_para_servidor_de_teste()
    {
        var settings = Ler(Environments.Development, ("Email:Mode", "Smtp"), ("Email:Smtp:Host", "localhost"), ("Email:Smtp:Port", "1025"), ("Email:Smtp:UseStartTls", "false"));

        Assert.Equal(SmtpSecurity.None, settings.Smtp!.Security);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Fora_de_Development_sem_configuracao_nao_sobe(string ambiente)
    {
        var erro = Assert.Throws<InvalidOperationException>(() => Ler(ambiente));

        Assert.Contains("Email__Mode", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fora_de_Development_sem_remetente_nao_sobe()
    {
        var erro = Assert.Throws<InvalidOperationException>(() => Ler(Environments.Production, ("Email:Mode", "Smtp"), ("Email:Smtp:Host", "smtp.exemplo.com")));

        Assert.Contains("Email__From", erro.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Email:Mode", "Correio", "Email:Mode")]
    [InlineData("Email:From", "isto não é e-mail", "Email:From")]
    [InlineData("Email:Smtp:Host", " ", "Email__Smtp__Host")]
    [InlineData("Email:Smtp:Port", "0", "Email:Smtp:Port")]
    [InlineData("Email:Smtp:Port", "70000", "Email:Smtp:Port")]
    [InlineData("Email:Smtp:UseStartTls", "talvez", "Email:Smtp:UseStartTls")]
    [InlineData("Email:Smtp:UserName", "usuario", "Email__Smtp__Password")]
    public void Valor_invalido_nao_sobe(string chave, string valor, string esperado)
    {
        var valores = s_smtpCompleto.Where(v => v.Item1 != chave).Append((chave, valor)).ToArray();

        var erro = Assert.Throws<InvalidOperationException>(() => Ler(Environments.Production, valores));

        Assert.Contains(esperado, erro.Message, StringComparison.Ordinal);
        Assert.Contains("README", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Valor_invalido_tambem_nao_sobe_em_Development()
    {
        Assert.Throws<InvalidOperationException>(() => Ler(Environments.Development, ("Email:Mode", "Correio")));
    }

    [Fact]
    public void Fora_de_Development_a_API_nao_sobe_sem_a_configuracao_de_e_mail()
    {
        using var factory = new ProductionFactory(comEmail: false);

        var erro = Assert.ThrowsAny<Exception>(() => factory.Services);

        Assert.Contains("Email__Mode", Mensagens(erro), StringComparison.Ordinal);
    }

    [Fact]
    public void Fora_de_Development_a_API_sobe_com_o_SMTP_configurado()
    {
        using var factory = new ProductionFactory(comEmail: true);

        Assert.NotNull(factory.Services);
    }

    private static string Mensagens(Exception erro)
    {
        var mensagens = new List<string>();
        for (Exception? e = erro; e is not null; e = e.InnerException)
        {
            mensagens.Add(e.Message);
        }
        return string.Join(" | ", mensagens);
    }

    private sealed class ProductionFactory(bool comEmail) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:MtgDecks", "Server=localhost;Database=mtgdecks_tests;User=test");
            builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(new byte[32]));
            if (comEmail)
            {
                foreach (var (chave, valor) in s_smtpCompleto)
                {
                    builder.UseSetting(chave, valor);
                }
            }
        }
    }
}
