using MtgDecks.Application.Cards;

namespace MtgDecks.Infrastructure.Scryfall;

/// <summary>
/// Espaça o início das chamadas à Scryfall em no mínimo 100 ms (cerca de 10 por segundo, o limite que ela pede).
/// Cada chamada reserva o próximo horário livre e espera por ele; as respostas lentas não seguram a fila.
/// A fila tem teto: se a espera passar de <see cref="MaxWait"/>, a chamada é recusada na hora (503), em vez de
/// empurrar todas as outras para além do timeout. Singleton: vale para a API inteira.
/// </summary>
public sealed class ScryfallRateGate(TimeProvider time)
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(100);

    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(3);

    private readonly Lock _lock = new();
    private DateTimeOffset _nextSlot = DateTimeOffset.MinValue;

    public Task WaitTurnAsync(CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var slot = _nextSlot > now ? _nextSlot : now;
            wait = slot - now;
            if (wait > MaxWait)
            {
                throw new CardCatalogUnavailableException("A Scryfall está com muitas consultas agora. Tente de novo em instantes.");
            }
            _nextSlot = slot + MinimumInterval;
        }
        return wait > TimeSpan.Zero ? Task.Delay(wait, time, cancellationToken) : Task.CompletedTask;
    }
}

/// <summary>Passa cada chamada HTTP para a Scryfall pelo <see cref="ScryfallRateGate"/>, inclusive as novas tentativas.</summary>
internal sealed class ScryfallRateLimitHandler(ScryfallRateGate gate) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await gate.WaitTurnAsync(cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}
