using MtgDecks.Domain.Decks;

namespace MtgDecks.Domain.Tests.Decks;

public class DeckColorSymbolsTests
{
    [Fact]
    public void Simbolos_viram_cores_e_voltam_na_ordem_WUBRG()
    {
        var cores = DeckColorSymbols.FromSymbols(["G", "w", "U", "C"]);

        Assert.Equal(DeckColors.White | DeckColors.Blue | DeckColors.Green, cores);
        Assert.Equal(["W", "U", "G"], cores.ToSymbols());
        Assert.Empty(DeckColors.Colorless.ToSymbols());
    }
}
