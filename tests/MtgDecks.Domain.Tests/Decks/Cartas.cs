using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;

namespace MtgDecks.Domain.Tests.Decks;

/// <summary>Atalhos para montar decks nos testes.</summary>
internal static class Cartas
{
    public static DeckCardData Carta(string nome, int quantidade, DeckZone zona = DeckZone.Main, DeckColors cores = DeckColors.Colorless,
        DeckColors? identidade = null, bool basico = false, bool qualquerNumero = false, bool comandante = false, Guid? id = null) =>
        new(nome, zona, quantidade, id ?? Guid.NewGuid(), basico, qualquerNumero, comandante, cores, identidade ?? cores);

    public static DeckCardData Basico(string nome, int quantidade, DeckColors identidade = DeckColors.Colorless) =>
        Carta(nome, quantidade, basico: true, identidade: identidade);

    /// <summary>N cartas diferentes com 1 cópia cada (bom para Commander e para encher o deck).</summary>
    public static IEnumerable<DeckCardData> Diferentes(int quantidade, DeckZone zona = DeckZone.Main, string prefixo = "Carta") =>
        Enumerable.Range(1, quantidade).Select(i => Carta($"{prefixo} {i}", 1, zona));

    /// <summary>Deck principal com o total pedido, em grupos de 4 cópias (válido em qualquer formato de 60).</summary>
    public static IEnumerable<DeckCardData> Principal(int total)
    {
        var i = 0;
        while (total > 0)
        {
            var n = Math.Min(4, total);
            yield return Carta($"Principal {++i}", n);
            total -= n;
        }
    }

    public static CardInfo Info(DeckCardData carta, Dictionary<string, string> legalidades, bool podeSerComandante = false) =>
        new(carta.ScryfallId!.Value, carta.Name, podeSerComandante ? "Legendary Creature — Teste" : "Instant", null, 0,
            carta.Colors, carta.ColorIdentity, legalidades, null, null, "normal");
}
