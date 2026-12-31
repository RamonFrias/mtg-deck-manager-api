using System.Threading.Channels;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MtgDecks.Application.Users;

namespace MtgDecks.Infrastructure.Email;

/// <summary>
/// Fila em memória dos códigos a enviar. O cadastro e o reenvio só põem na fila e respondem: não esperam o SMTP, não
/// falham se ele estiver fora do ar, e o tempo de resposta não revela se a conta existe (ADR 0013).
/// </summary>
internal sealed class ConfirmationEmailQueue
{
    // Bem acima do que o limite de requisições por IP deixa chegar; cheia, o envio é descartado (a pessoa pede outro).
    public const int Capacity = 1000;

    private readonly Channel<ConfirmationCodeMessage> _channel = Channel.CreateBounded<ConfirmationCodeMessage>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public bool TryEnqueue(ConfirmationCodeMessage message) => _channel.Writer.TryWrite(message);

    public IAsyncEnumerable<ConfirmationCodeMessage> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

/// <summary>Implementação de <see cref="IConfirmationCodeSender"/> na API: põe na fila do <see cref="ConfirmationEmailWorker"/>.</summary>
internal sealed partial class QueuedConfirmationCodeSender(ConfirmationEmailQueue queue, ILogger<QueuedConfirmationCodeSender> logger)
    : IConfirmationCodeSender
{
    public Task SendAsync(ConfirmationCodeMessage message, CancellationToken cancellationToken)
    {
        if (!queue.TryEnqueue(message))
        {
            LogQueueFull(message.UserName);
        }
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fila de e-mails cheia: o código de {UserName} não foi enviado (a pessoa pode pedir outro).")]
    private partial void LogQueueFull(string userName);
}

/// <summary>
/// Envia, em segundo plano e um por vez, os códigos da fila. Falha de envio fica no log, sem o código (da recusa do
/// SMTP, só os códigos de status: a mensagem do servidor costuma repetir o endereço), e não derruba o serviço; a
/// pessoa pede outro código. O que estiver na fila quando a API parar se perde.
/// </summary>
internal sealed partial class ConfirmationEmailWorker(
    ConfirmationEmailQueue queue,
    IEmailTransport transport,
    EmailSettings settings,
    ILogger<ConfirmationEmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var message in queue.ReadAllAsync(stoppingToken))
            {
                await SendAsync(message, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // A API está parando.
        }
    }

    internal async Task SendAsync(ConfirmationCodeMessage message, CancellationToken cancellationToken)
    {
        try
        {
            if (settings.LogCodes)
            {
                LogCode(message.UserName, message.Code, settings.PickupDirectory);
            }
            await transport.SendAsync(ConfirmationEmail.Build(settings.From, message), cancellationToken);
        }
        catch (SmtpCommandException ex)
        {
            // A mensagem da recusa vem do servidor e costuma repetir o endereço ("550 <fulano@...> ..."): só os códigos.
            LogSmtpRejected(message.UserName, ex.ErrorCode.ToString(), (int)ex.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogSendFailed(ex, message.UserName);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "[só em Development] Código de confirmação de {UserName}: {Code} (o .eml fica em {PickupDirectory}).")]
    private partial void LogCode(string userName, string code, string pickupDirectory);

    [LoggerMessage(Level = LogLevel.Error, Message = "O servidor SMTP recusou o código de confirmação de {UserName}: {ErrorCode}, status {StatusCode}.")]
    private partial void LogSmtpRejected(string userName, string errorCode, int statusCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Não foi possível enviar o código de confirmação de {UserName}.")]
    private partial void LogSendFailed(Exception exception, string userName);
}
