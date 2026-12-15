using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace MtgDecks.Infrastructure.Email;

/// <summary>Por onde a mensagem sai: pasta local ou SMTP, conforme <see cref="EmailSettings.Mode"/>.</summary>
internal interface IEmailTransport
{
    Task SendAsync(MimeMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Modo Arquivo: grava cada mensagem como <c>.eml</c> na pasta configurada (abre em qualquer cliente de e-mail).
/// Nada sai para a internet.
/// </summary>
internal sealed class PickupDirectoryTransport(EmailSettings settings, TimeProvider clock) : IEmailTransport
{
    public async Task SendAsync(MimeMessage message, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(settings.PickupDirectory);

        // Data na frente para os arquivos ficarem em ordem; o Guid evita colisão no mesmo segundo.
        var name = $"{clock.GetUtcNow():yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.eml";
        await message.WriteToAsync(Path.Combine(settings.PickupDirectory, name), cancellationToken);
    }
}

/// <summary>Modo Smtp: uma conexão por mensagem, que é pouco volume (um e-mail por cadastro ou reenvio).</summary>
internal sealed class SmtpTransport(EmailSettings settings) : IEmailTransport
{
    private const int TimeoutMilliseconds = 30_000;

    public async Task SendAsync(MimeMessage message, CancellationToken cancellationToken)
    {
        var smtp = settings.Smtp ?? throw new InvalidOperationException("Modo Smtp sem a seção Email:Smtp.");

        using var client = new SmtpClient { Timeout = TimeoutMilliseconds };
        await client.ConnectAsync(
            smtp.Host,
            smtp.Port,
            smtp.Security switch
            {
                SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
                SmtpSecurity.Tls => SecureSocketOptions.SslOnConnect,
                _ => SecureSocketOptions.None,
            },
            cancellationToken);
        if (smtp.UserName is not null)
        {
            await client.AuthenticateAsync(smtp.UserName, smtp.Password ?? string.Empty, cancellationToken);
        }
        await client.SendAsync(new SendRequest(message), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }
}
