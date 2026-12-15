namespace MtgDecks.Domain;

/// <summary>Regra de negócio violada. A mensagem é em português e pode ir para o usuário.</summary>
public sealed class DomainException(string message) : Exception(message);
