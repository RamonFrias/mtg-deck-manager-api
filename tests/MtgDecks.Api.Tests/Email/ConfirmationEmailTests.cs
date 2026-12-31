using Microsoft.Extensions.Logging;
using MimeKit;
using MtgDecks.Application.Users;
using MtgDecks.Infrastructure.Email;

namespace MtgDecks.Api.Tests.Email;

/// <summary>O e-mail do código e o modo Arquivo (ADR 0013): o .eml sai com o código, em segundo plano.</summary>
public sealed class ConfirmationEmailTests : IDisposable
{
    private readonly string _pasta = Path.Combine(Path.GetTempPath(), $"mtgdecks-emails-{Guid.NewGuid():N}");
    private readonly ColetorDeLog<ConfirmationEmailWorker> _log = new();

    private static readonly ConfirmationCodeMessage s_mensagem =
        new("Jace <b>Beleren</b>", "jace@exemplo.com", "042137", TimeSpan.FromMinutes(15));

    public void Dispose()
    {
        if (Directory.Exists(_pasta))
        {
            Directory.Delete(_pasta, recursive: true);
        }
    }

    private EmailSettings Configuracao(bool logCodes = false) => new()
    {
        Mode = EmailMode.Arquivo,
        From = MailboxAddress.Parse("MTG Deck Manager <nao-responda@exemplo.com>"),
        PickupDirectory = _pasta,
        LogCodes = logCodes,
    };

    private ConfirmationEmailWorker Worker(EmailSettings settings, IEmailTransport? transport = null) =>
        new(new ConfirmationEmailQueue(), transport ?? new PickupDirectoryTransport(settings, TimeProvider.System), settings, _log);

    [Fact]
    public async Task Modo_Arquivo_grava_o_eml_com_o_codigo_e_a_validade()
    {
        var ct = TestContext.Current.CancellationToken;

        await Worker(Configuracao()).SendAsync(s_mensagem, ct);

        var arquivo = Assert.Single(Directory.GetFiles(_pasta, "*.eml"));
        var email = await MimeMessage.LoadAsync(arquivo, ct);
        Assert.Equal("jace@exemplo.com", Assert.Single(email.To.Mailboxes).Address);
        Assert.Equal("nao-responda@exemplo.com", Assert.Single(email.From.Mailboxes).Address);
        Assert.Equal("Seu código de confirmação do MTG Deck Manager", email.Subject);
        Assert.DoesNotContain("042137", email.Subject, StringComparison.Ordinal);
        Assert.Contains("042137", email.TextBody, StringComparison.Ordinal);
        Assert.Contains("15 minutos", email.TextBody, StringComparison.Ordinal);
        Assert.Contains("Olá, Jace <b>Beleren</b>!", email.TextBody, StringComparison.Ordinal);
        Assert.Contains("042137", email.HtmlBody, StringComparison.Ordinal);
        // O nome de usuário aceita quase tudo (ADR 0007): no HTML ele vai codificado.
        Assert.Contains("Jace &lt;b&gt;Beleren&lt;/b&gt;", email.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Com_LogCodes_o_codigo_vai_para_o_log()
    {
        await Worker(Configuracao(logCodes: true)).SendAsync(s_mensagem, TestContext.Current.CancellationToken);

        Assert.Contains(_log.Entradas, e => e.Level == LogLevel.Information && e.Message.Contains("042137", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sem_LogCodes_o_codigo_nao_vai_para_o_log()
    {
        await Worker(Configuracao()).SendAsync(s_mensagem, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(_log.Entradas, e => e.Message.Contains("042137", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Falha_no_envio_vai_para_o_log_sem_o_codigo_nem_o_e_mail_e_nao_derruba_o_worker()
    {
        await Worker(Configuracao(), new TransporteQueFalha()).SendAsync(s_mensagem, TestContext.Current.CancellationToken);

        var erro = Assert.Single(_log.Entradas, e => e.Level == LogLevel.Error);
        Assert.IsType<IOException>(erro.Exception);
        Assert.DoesNotContain("042137", erro.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("jace@exemplo.com", erro.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task O_codigo_posto_na_fila_e_gravado_em_segundo_plano()
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = Configuracao();
        var fila = new ConfirmationEmailQueue();
        var worker = new ConfirmationEmailWorker(fila, new PickupDirectoryTransport(settings, TimeProvider.System), settings, _log);
        var sender = new QueuedConfirmationCodeSender(fila, new ColetorDeLog<QueuedConfirmationCodeSender>());

        await worker.StartAsync(ct);
        try
        {
            await sender.SendAsync(s_mensagem, ct);

            var limite = DateTime.UtcNow.AddSeconds(10);
            while (!(Directory.Exists(_pasta) && Directory.GetFiles(_pasta, "*.eml").Length > 0) && DateTime.UtcNow < limite)
            {
                await Task.Delay(50, ct);
            }
            Assert.Single(Directory.GetFiles(_pasta, "*.eml"));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class TransporteQueFalha : IEmailTransport
    {
        public Task SendAsync(MimeMessage message, CancellationToken cancellationToken) =>
            throw new IOException("Servidor SMTP fora do ar.");
    }
}
