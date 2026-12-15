using System.Collections.Concurrent;
using System.Collections.Immutable;
using MtgDecks.Application.Users;

namespace MtgDecks.Api.Tests;

/// <summary>
/// Envio do código de confirmação em memória para os testes de integração (ADR 0013): nada vai para a fila, a pasta
/// ou o SMTP. Guarda tudo o que foi enviado, por nome de usuário, para o teste ler o código.
/// </summary>
public sealed class FakeConfirmationCodeSender : IConfirmationCodeSender
{
    private readonly ConcurrentDictionary<string, ImmutableList<ConfirmationCodeMessage>> _sent = new(StringComparer.OrdinalIgnoreCase);

    public Task SendAsync(ConfirmationCodeMessage message, CancellationToken cancellationToken)
    {
        _sent.AddOrUpdate(message.UserName, _ => [message], (_, list) => list.Add(message));
        return Task.CompletedTask;
    }

    /// <summary>Tudo o que foi enviado para o usuário, do mais antigo ao mais novo.</summary>
    public IReadOnlyList<ConfirmationCodeMessage> SentTo(string userName) =>
        _sent.TryGetValue(userName, out var list) ? list : [];

    /// <summary>O último código enviado para o usuário. Falha o teste se nenhum foi enviado.</summary>
    public string LastCode(string userName) =>
        SentTo(userName) is [.., var last] ? last.Code : throw new InvalidOperationException($"Nenhum código enviado para '{userName}'.");
}
