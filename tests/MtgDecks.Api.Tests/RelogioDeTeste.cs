namespace MtgDecks.Api.Tests;

/// <summary>Relógio controlado pelo teste (expiração e intervalo de reenvio). Começa na hora real.</summary>
public sealed class RelogioDeTeste : TimeProvider
{
    private DateTimeOffset _agora = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _agora;

    public void Avancar(TimeSpan tempo) => _agora += tempo;
}
