using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using MimeKit;

namespace MtgDecks.Infrastructure.Email;

/// <summary>Como o e-mail sai da API (ADR 0013).</summary>
public enum EmailMode
{
    /// <summary>Grava o <c>.eml</c> numa pasta; nada sai para a internet. Padrão em Development.</summary>
    Arquivo,

    /// <summary>Envia por um servidor SMTP.</summary>
    Smtp,
}

/// <summary>
/// Configuração do envio de e-mail, lida da seção <c>Email</c> na subida da API. A senha do SMTP vem só de user-secrets
/// ou variável de ambiente (<c>Email__Smtp__Password</c>), nunca do appsettings versionado.
/// </summary>
public sealed class EmailSettings
{
    public const string SectionName = "Email";
    public const string DefaultPickupDirectory = "emails";
    public const int DefaultSmtpPort = 587;

    // Remetente usado só em Development e Testing quando Email:From não está configurado.
    private const string DevelopmentFrom = "MTG Deck Manager <nao-responda@localhost>";

    public required EmailMode Mode { get; init; }

    public required MailboxAddress From { get; init; }

    /// <summary>Pasta absoluta dos <c>.eml</c> (modo Arquivo).</summary>
    public required string PickupDirectory { get; init; }

    public SmtpSettings? Smtp { get; init; }

    /// <summary>Escreve o código no log. Só em Development com o modo Arquivo, para testar sem abrir o <c>.eml</c>.</summary>
    public bool LogCodes { get; init; }

    /// <summary>
    /// Lê e confere a configuração. Fora de Development e Testing, <c>Email:Mode</c> e <c>Email:From</c> são
    /// obrigatórios; valor inválido impede a API de subir em qualquer ambiente, com uma mensagem do que configurar.
    /// </summary>
    public static EmailSettings FromConfiguration(IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection(SectionName);
        var isLocal = environment.IsDevelopment() || environment.IsEnvironment("Testing");

        var mode = ReadMode(section["Mode"], isLocal);
        var from = ReadFrom(section["From"], isLocal);

        var pickup = section["PickupDirectory"] is { Length: > 0 } directory ? directory.Trim() : DefaultPickupDirectory;
        if (!Path.IsPathRooted(pickup))
        {
            pickup = Path.Combine(environment.ContentRootPath, pickup);
        }

        return new EmailSettings
        {
            Mode = mode,
            From = from,
            PickupDirectory = pickup,
            Smtp = mode == EmailMode.Smtp ? SmtpSettings.FromConfiguration(section.GetSection("Smtp"), isLocal) : null,
            LogCodes = mode == EmailMode.Arquivo && environment.IsDevelopment(),
        };
    }

    private static EmailMode ReadMode(string? value, bool isLocal)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return isLocal
                ? EmailMode.Arquivo
                : throw Missing("Envio de e-mail não configurado: defina Email__Mode=Smtp, Email__From e Email__Smtp__Host");
        }

        return Enum.TryParse<EmailMode>(value.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : throw Missing($"Email:Mode tem o valor '{value}'; use Smtp ou Arquivo");
    }

    private static MailboxAddress ReadFrom(string? value, bool isLocal)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return isLocal
                ? MailboxAddress.Parse(DevelopmentFrom)
                : throw Missing("Remetente do e-mail não configurado: defina Email__From (ex.: MTG Deck Manager <nao-responda@seu-dominio>)");
        }

        return MailboxAddress.TryParse(value.Trim(), out var from) && from.Address.Contains('@', StringComparison.Ordinal)
            ? from
            : throw Missing($"Email:From tem o valor '{value}', que não é um endereço de e-mail válido");
    }

    internal static InvalidOperationException Missing(string message) =>
        new($"{message} (passo a passo na seção \"E-mail\" do README).");
}

/// <summary>Como a conexão SMTP é protegida.</summary>
public enum SmtpSecurity
{
    /// <summary>Exige STARTTLS (porta 587, o padrão): sem a oferta do servidor, a conexão falha em vez de seguir sem TLS.</summary>
    StartTls,

    /// <summary>TLS direto desde a conexão (porta 465).</summary>
    Tls,

    /// <summary>Sem TLS: só em Development e Testing, para um servidor de teste local (ex.: Mailpit).</summary>
    None,
}

/// <summary>Servidor SMTP (seção <c>Email:Smtp</c>).</summary>
public sealed class SmtpSettings
{
    public const int ImplicitTlsPort = 465;

    public required string Host { get; init; }

    public required int Port { get; init; }

    /// <summary>
    /// <c>Email:Smtp:UseStartTls</c>. true (padrão): exige STARTTLS. false: TLS direto na porta 465; em outra porta,
    /// sem TLS, o que só é aceito em Development e Testing (fora deles, a senha poderia trafegar em texto puro).
    /// </summary>
    public required bool UseStartTls { get; init; }

    public required SmtpSecurity Security { get; init; }

    public string? UserName { get; init; }

    public string? Password { get; init; }

    internal static SmtpSettings FromConfiguration(IConfigurationSection section, bool isLocal)
    {
        var host = section["Host"];
        if (string.IsNullOrWhiteSpace(host))
        {
            throw EmailSettings.Missing("Servidor SMTP não configurado: defina Email__Smtp__Host");
        }

        var port = ReadPort(section["Port"]);

        var startTlsText = section["UseStartTls"];
        bool useStartTls;
        if (string.IsNullOrWhiteSpace(startTlsText))
        {
            useStartTls = true;
        }
        else if (!bool.TryParse(startTlsText.Trim(), out useStartTls))
        {
            throw EmailSettings.Missing($"Email:Smtp:UseStartTls tem o valor '{startTlsText}'; use true ou false");
        }

        var security = useStartTls ? SmtpSecurity.StartTls
            : port == ImplicitTlsPort ? SmtpSecurity.Tls
            : isLocal ? SmtpSecurity.None
            : throw EmailSettings.Missing(
                $"Email:Smtp:UseStartTls=false na porta {port} enviaria sem TLS; fora de Development use a porta {ImplicitTlsPort} (TLS direto) ou UseStartTls=true");

        var userName = section["UserName"] is { } user && !string.IsNullOrWhiteSpace(user) ? user.Trim() : null;
        var password = section["Password"] is { Length: > 0 } secret ? secret : null;
        if (userName is not null && password is null)
        {
            throw EmailSettings.Missing("Email:Smtp:UserName está configurado, mas a senha não: defina Email__Smtp__Password por variável de ambiente ou user-secrets");
        }

        return new SmtpSettings
        {
            Host = host.Trim(),
            Port = port,
            UseStartTls = useStartTls,
            Security = security,
            UserName = userName,
            Password = password,
        };
    }

    private static int ReadPort(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return EmailSettings.DefaultSmtpPort;
        }

        return int.TryParse(value.Trim(), out var port) && port is > 0 and <= 65535
            ? port
            : throw EmailSettings.Missing($"Email:Smtp:Port tem o valor '{value}'; use um número de 1 a 65535");
    }
}
