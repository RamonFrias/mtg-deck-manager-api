using System.Globalization;
using System.Net;
using MimeKit;
using MtgDecks.Application.Users;

namespace MtgDecks.Infrastructure.Email;

/// <summary>
/// Monta o e-mail do código de confirmação (ADR 0013): texto simples e HTML, em português, com o código e a validade.
/// Leva só o nome de usuário, nenhum outro dado da conta.
/// </summary>
internal static class ConfirmationEmail
{
    public const string Subject = "Seu código de confirmação do MTG Deck Manager";

    public static MimeMessage Build(MailboxAddress from, ConfirmationCodeMessage message)
    {
        var minutes = ((int)message.Validity.TotalMinutes).ToString(CultureInfo.InvariantCulture);

        var text = $"""
            Olá, {message.UserName}!

            Seu código de confirmação do MTG Deck Manager é:

            {message.Code}

            Ele vale por {minutes} minutos. Se você não criou uma conta, ignore este e-mail.
            """;

        // O nome de usuário aceita quase qualquer caractere (ADR 0007): no HTML ele vai codificado.
        var html = $"""
            <p>Olá, {WebUtility.HtmlEncode(message.UserName)}!</p>
            <p>Seu código de confirmação do MTG Deck Manager é:</p>
            <p style="font-size:28px;font-weight:bold;letter-spacing:6px;font-family:monospace">{message.Code}</p>
            <p>Ele vale por {minutes} minutos. Se você não criou uma conta, ignore este e-mail.</p>
            """;

        var email = new MimeMessage();
        email.From.Add(from);
        email.To.Add(new MailboxAddress(message.UserName, message.Email));
        email.Subject = Subject;
        email.Body = new BodyBuilder { TextBody = text, HtmlBody = html }.ToMessageBody();
        return email;
    }
}
