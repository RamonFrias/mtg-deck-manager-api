namespace MtgDecks.Application.Users;

/// <summary>Código de confirmação a enviar: o nome de usuário vai no texto do e-mail; nenhum outro dado da conta.</summary>
public sealed record ConfirmationCodeMessage(string UserName, string Email, string Code, TimeSpan Validity);

/// <summary>
/// Envio do código de confirmação de e-mail (ADR 0013). A Infrastructure grava o e-mail numa pasta (desenvolvimento)
/// ou o envia por SMTP; nos testes, um fake guarda o código em memória.
/// </summary>
public interface IConfirmationCodeSender
{
    /// <summary>
    /// Entrega o código para envio. A implementação da Infrastructure põe numa fila e envia em segundo plano: quem
    /// chama não espera o SMTP, e a resposta da API não muda de tempo conforme a conta existe ou não.
    /// </summary>
    Task SendAsync(ConfirmationCodeMessage message, CancellationToken cancellationToken);
}
