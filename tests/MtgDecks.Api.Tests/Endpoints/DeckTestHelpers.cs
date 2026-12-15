using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MtgDecks.Api.Tests.Endpoints;

/// <summary>Contratos e atalhos usados pelos testes de deck (cópias dos records da API, para o teste pegar mudança de contrato).</summary>
internal static class DeckTestHelpers
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public sealed record Owner(Guid Id, string UserName);

    public sealed record Counts(int Main, int Sideboard, int Commander);

    public sealed record Card(string Name, int Quantity, string Zone, Guid? ScryfallId, string? ManaCost, string? ImageUrl);

    public sealed record Issue(string Code, string Message, string? CardName);

    public sealed record Deck(
        Guid Id, string Name, string? Description, string Format, bool IsPublic, string[] Colors, Owner Owner, bool IsOwner,
        Counts Counts, bool IsComplete, Card[] Cards, Issue[] Warnings, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

    public sealed record Summary(Guid Id, string Name, string Format, bool IsPublic, string[] Colors, Owner Owner, Counts Counts, bool IsComplete, DateTimeOffset UpdatedAt);

    public sealed record PageOf(Summary[] Items, int Page, int PageSize, int TotalCount);

    public sealed record RulesProblem(int Status, string Title, Issue[] RuleErrors, Issue[] Warnings);

    public static object Linha(string name, int quantity, string zone = "main") => new { name, quantity, zone };

    public static object Novo(string name, string format, bool isPublic = false, string? description = null, params object[] cards) =>
        new { name, description, format, isPublic, cards };

    /// <summary>Burn de 60 cartas, válido no Modern: 4 Lightning Bolt e 56 Mountain.</summary>
    public static object[] Burn60 => [Linha("Lightning Bolt", 4), Linha("Mountain", 56)];

    public static async Task<(HttpClient Client, string UserName)> ClienteLogado(MySqlFixture db, CancellationToken ct)
    {
        var client = db.CreateClient();
        var nome = $"deck-{Guid.NewGuid():N}"[..20];
        var response = await client.PostAsJsonAsync("/api/auth/register", new { userName = nome, email = $"{nome}@exemplo.com", password = "Senha#123" }, ct);
        response.EnsureSuccessStatusCode();
        return (client, nome);
    }

    public static async Task<Deck> Criar(HttpClient client, object deck, CancellationToken ct)
    {
        var response = await client.PostAsJsonAsync("/api/decks", deck, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Deck>(Json, ct))!;
    }

    public static async Task<T> Ler<T>(HttpResponseMessage response, CancellationToken ct) =>
        (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
}
