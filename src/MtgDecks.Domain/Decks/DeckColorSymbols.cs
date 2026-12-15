namespace MtgDecks.Domain.Decks;

/// <summary>Conversão entre <see cref="DeckColors"/> e os símbolos do Magic (W, U, B, R, G), usados pela Scryfall e pela API.</summary>
public static class DeckColorSymbols
{
    private static readonly (DeckColors Color, string Symbol)[] s_symbols =
    [
        (DeckColors.White, "W"),
        (DeckColors.Blue, "U"),
        (DeckColors.Black, "B"),
        (DeckColors.Red, "R"),
        (DeckColors.Green, "G"),
    ];

    /// <summary>Junta os símbolos numa combinação de cores. Símbolos desconhecidos (ex.: "C" de incolor) são ignorados.</summary>
    public static DeckColors FromSymbols(IEnumerable<string>? symbols)
    {
        var colors = DeckColors.Colorless;
        foreach (var symbol in symbols ?? [])
        {
            foreach (var (color, s) in s_symbols)
            {
                if (string.Equals(s, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    colors |= color;
                }
            }
        }
        return colors;
    }

    /// <summary>Os símbolos na ordem WUBRG. Incolor = lista vazia.</summary>
    public static IReadOnlyList<string> ToSymbols(this DeckColors colors) =>
        [.. s_symbols.Where(x => colors.HasFlag(x.Color)).Select(x => x.Symbol)];
}
