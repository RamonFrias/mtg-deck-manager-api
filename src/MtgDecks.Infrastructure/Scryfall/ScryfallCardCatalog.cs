using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MtgDecks.Application.Cards;
using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Infrastructure.Scryfall;

/// <summary>
/// Cache só das respostas da Scryfall, com tamanho máximo: o texto do autocomplete vem do usuário e, sem limite,
/// qualquer um encheria a memória da API mandando buscas diferentes.
/// </summary>
public sealed class ScryfallCache : IDisposable
{
    public const int MaxEntries = 20_000;

    public MemoryCache Cache { get; } = new(new MemoryCacheOptions { SizeLimit = MaxEntries });

    public void Dispose() => Cache.Dispose();
}

/// <summary>
/// <see cref="ICardCatalog"/> pela API pública da Scryfall (skill scryfall): cabeçalhos obrigatórios, cache de 12 horas,
/// limite de taxa (<see cref="ScryfallRateGate"/>) e novas tentativas com backoff (resiliência configurada na DI).
/// </summary>
public sealed partial class ScryfallCardCatalog(HttpClient http, ScryfallCache cache, ILogger<ScryfallCardCatalog> logger)
    : ICardCatalog
{
    /// <summary>Máximo de identificadores por chamada do /cards/collection.</summary>
    public const int CollectionBatchSize = 75;

    public const int AutocompleteMinLength = 2;

    /// <summary>Quantos nomes não encontrados no lote ainda tentam o /cards/named, um por um (limite de chamadas).</summary>
    public const int MaxExactRetries = 20;

    private static readonly TimeSpan s_ttl = TimeSpan.FromHours(12);

    /// <summary>Carta que sumiu da Scryfall: lembra por pouco tempo, para um deck público não refazer a chamada a cada visita.</summary>
    private static readonly TimeSpan s_missingTtl = TimeSpan.FromHours(1);

    /// <summary>Guarda também o "não achei", para o mesmo nome errado não ir à Scryfall toda vez.</summary>
    private sealed record CachedCard(CardInfo? Card);

    public async Task<IReadOnlyList<string>> AutocompleteAsync(string query, CancellationToken cancellationToken)
    {
        var q = query.Trim();
        if (q.Length < AutocompleteMinLength)
        {
            return [];
        }

        var key = "ac:" + q.ToLowerInvariant();
        if (cache.Cache.TryGetValue(key, out IReadOnlyList<string>? cached) && cached is not null)
        {
            return cached;
        }

        using var response = await SendAsync(
            ct => http.GetAsync($"cards/autocomplete?q={Uri.EscapeDataString(q)}", ct), cancellationToken);
        EnsureSuccess(response);
        var list = await ReadAsync<ScryfallList<string>>(response, cancellationToken);
        IReadOnlyList<string> names = [.. (list?.Data ?? []).Take(20)];

        Store(key, names);
        return names;
    }

    public async Task<CardInfo?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var key = NameKey(trimmed);
        if (cache.Cache.TryGetValue(key, out CachedCard? cached) && cached is not null)
        {
            return cached.Card;
        }

        var card = await GetNamedAsync("exact", trimmed, cancellationToken)
            ?? await GetNamedAsync("fuzzy", trimmed, cancellationToken);

        Store(key, new CachedCard(card));
        if (card is not null)
        {
            Store(IdKey(card.ScryfallId), new CachedCard(card));
        }
        return card;
    }

    public async Task<CardLookup> FindByNamesAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, CardInfo>(StringComparer.OrdinalIgnoreCase);
        var notFound = new List<string>();
        var missing = new List<string>();

        foreach (var name in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (cache.Cache.TryGetValue(NameKey(name), out CachedCard? cached) && cached is not null)
            {
                if (cached.Card is null)
                {
                    notFound.Add(name);
                }
                else
                {
                    found[name] = cached.Card;
                }
            }
            else
            {
                missing.Add(name);
            }
        }

        var retry = new List<string>();
        foreach (var batch in missing.Chunk(CollectionBatchSize))
        {
            var cards = await PostCollectionAsync([.. batch.Select(n => (object)new { name = n })], cancellationToken);
            foreach (var name in batch)
            {
                if (cards.FirstOrDefault(c => Matches(c, name)) is { } card)
                {
                    Remember(name, card, found);
                }
                else
                {
                    retry.Add(name);
                }
            }
        }

        // O /cards/collection só acha pelo nome completo; o Arena exporta só a frente das cartas de duas faces
        // ("Delver of Secrets"). O /cards/named?exact= acha pela face.
        // Acima do limite, o nome fica sem conferir (e fora do cache), em vez de virar "não existe".
        foreach (var name in retry.Take(MaxExactRetries))
        {
            if (await GetNamedAsync("exact", name, cancellationToken) is { } card)
            {
                Remember(name, card, found);
            }
            else
            {
                Store(NameKey(name), new CachedCard(null));
                notFound.Add(name);
            }
        }

        return new CardLookup(found, notFound, [.. retry.Skip(MaxExactRetries)]);
    }

    public async Task<IReadOnlyDictionary<Guid, CardInfo>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, CardInfo>();
        var missing = new List<Guid>();
        foreach (var id in ids.Distinct())
        {
            if (cache.Cache.TryGetValue(IdKey(id), out CachedCard? cached) && cached is not null)
            {
                if (cached.Card is not null)
                {
                    result[id] = cached.Card;
                }
            }
            else
            {
                missing.Add(id);
            }
        }

        foreach (var batch in missing.Chunk(CollectionBatchSize))
        {
            var cards = await PostCollectionAsync([.. batch.Select(id => (object)new { id })], cancellationToken);
            foreach (var card in cards)
            {
                result[card.ScryfallId] = card;
                Store(IdKey(card.ScryfallId), new CachedCard(card));
            }
            foreach (var id in batch.Where(id => !result.ContainsKey(id)))
            {
                Store(IdKey(id), new CachedCard(null), s_missingTtl);
            }
        }

        return result;
    }

    private void Remember(string name, CardInfo card, Dictionary<string, CardInfo> found)
    {
        found[name] = card;
        Store(NameKey(name), new CachedCard(card));
        Store(IdKey(card.ScryfallId), new CachedCard(card));
    }

    private async Task<CardInfo?> GetNamedAsync(string mode, string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            ct => http.GetAsync($"cards/named?{mode}={Uri.EscapeDataString(name)}", ct), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // não existe ou, no fuzzy, o nome é ambíguo
        }
        EnsureSuccess(response);
        var card = await ReadAsync<ScryfallCard>(response, cancellationToken);
        return card is null ? null : ToCardInfo(card);
    }

    private async Task<IReadOnlyList<CardInfo>> PostCollectionAsync(object[] identifiers, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(
            ct => http.PostAsJsonAsync("cards/collection", new ScryfallCollectionRequest(identifiers), ct), cancellationToken);
        EnsureSuccess(response);
        var body = await ReadAsync<ScryfallCollectionResponse>(response, cancellationToken);
        return [.. (body?.Data ?? []).Select(ToCardInfo)];
    }

    /// <summary>Qualquer falha de rede, timeout ou circuito aberto vira <see cref="CardCatalogUnavailableException"/> (503 na API).</summary>
    private async Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogUnavailable(ex);
            throw new CardCatalogUnavailableException("A Scryfall não respondeu. Tente de novo em instantes.", ex);
        }
    }

    /// <summary>Corpo cortado ou fora do formato esperado também vira 503, não 500.</summary>
    private async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException or NotSupportedException)
        {
            LogUnavailable(ex);
            throw new CardCatalogUnavailableException("A Scryfall respondeu num formato inesperado. Tente de novo em instantes.", ex);
        }
    }

    private void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            LogUnexpectedStatus((int)response.StatusCode);
            throw new CardCatalogUnavailableException("A Scryfall não respondeu. Tente de novo em instantes.");
        }
    }

    private void Store<T>(string key, T value, TimeSpan? ttl = null) =>
        cache.Cache.Set(key, value, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = ttl ?? s_ttl });

    private static string NameKey(string name) => "name:" + name.ToLowerInvariant();

    private static string IdKey(Guid id) => "id:" + id.ToString("N");

    /// <summary>O nome pedido bate com o nome completo ("Frente // Verso") ou com o de uma das faces.</summary>
    private static bool Matches(CardInfo card, string name) =>
        string.Equals(card.Name, name, StringComparison.OrdinalIgnoreCase)
        || card.Name.Split(" // ").Any(face => string.Equals(face, name, StringComparison.OrdinalIgnoreCase));

    internal static CardInfo ToCardInfo(ScryfallCard card)
    {
        var faces = card.CardFaces ?? [];
        return new CardInfo(
            card.Id,
            card.Name,
            card.TypeLine ?? string.Join(" // ", faces.Select(f => f.TypeLine)),
            card.ManaCost ?? faces.FirstOrDefault()?.ManaCost,
            card.Cmc,
            DeckColorSymbols.FromSymbols(card.Colors ?? faces.SelectMany(f => f.Colors ?? [])),
            DeckColorSymbols.FromSymbols(card.ColorIdentity),
            card.Legalities ?? new Dictionary<string, string>(),
            card.OracleText ?? (faces.Length == 0 ? null : string.Join("\n//\n", faces.Select(f => f.OracleText))),
            card.ImageUris?.Normal ?? faces.FirstOrDefault()?.ImageUris?.Normal,
            card.Layout ?? "normal");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao chamar a Scryfall.")]
    private partial void LogUnavailable(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A Scryfall respondeu {StatusCode}.")]
    private partial void LogUnexpectedStatus(int statusCode);
}
