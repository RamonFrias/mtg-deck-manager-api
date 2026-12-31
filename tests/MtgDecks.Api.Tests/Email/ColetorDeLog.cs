using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MtgDecks.Api.Tests.Email;

/// <summary>Logger que guarda as mensagens formatadas, para o teste conferir o que foi (ou não) para o log.</summary>
internal sealed class ColetorDeLog<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entradas { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entradas.Enqueue((logLevel, formatter(state, exception), exception));
}
