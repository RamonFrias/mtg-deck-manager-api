using MtgDecks.Domain.Formats;

namespace MtgDecks.Domain.Tests.Formats;

public class FormatCatalogTests
{
    [Fact]
    public void Todos_os_formatos_do_enum_tem_regras()
    {
        Assert.All(Enum.GetValues<DeckFormat>(), f => Assert.Equal(f, FormatCatalog.Get(f).Format));
        Assert.Equal(Enum.GetValues<DeckFormat>().Length, FormatCatalog.All.Count);
    }

    [Theory]
    [InlineData(DeckFormat.Standard, "standard")]
    [InlineData(DeckFormat.Pioneer, "pioneer")]
    [InlineData(DeckFormat.Modern, "modern")]
    [InlineData(DeckFormat.Legacy, "legacy")]
    [InlineData(DeckFormat.Vintage, "vintage")]
    [InlineData(DeckFormat.Pauper, "pauper")]
    public void Formatos_de_60_tem_minimo_60_sem_maximo_sideboard_15_e_4_copias(DeckFormat formato, string chave)
    {
        var regras = FormatCatalog.Get(formato);

        Assert.Equal((60, (int?)null, (int?)15, (int?)4, false, false, chave),
            (regras.MinMainDeck!.Value, regras.MaxMainDeck, regras.MaxSideboard, regras.MaxCopies, regras.Singleton, regras.HasCommander, regras.ScryfallLegalityKey));
    }

    [Fact]
    public void Commander_tem_exatamente_100_singleton_sem_sideboard_e_com_comandante()
    {
        var regras = FormatCatalog.Get(DeckFormat.Commander);

        Assert.Equal((100, 100, 0, 1, true, true, "commander"),
            (regras.MinMainDeck!.Value, regras.MaxMainDeck!.Value, regras.MaxSideboard!.Value, regras.MaxCopies!.Value, regras.Singleton, regras.HasCommander, regras.ScryfallLegalityKey));
    }

    [Fact]
    public void Limitado_tem_minimo_40_e_Casual_nao_tem_regras()
    {
        var limitado = FormatCatalog.Get(DeckFormat.Limited);
        var casual = FormatCatalog.Get(DeckFormat.Casual);

        Assert.Equal(40, limitado.MinMainDeck);
        Assert.Null(limitado.MaxSideboard);
        Assert.Null(limitado.MaxCopies);
        Assert.Equal(new FormatRules(DeckFormat.Casual, "Casual", null, null, null, null, false, false, null), casual);
    }
}
