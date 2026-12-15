using MtgDecks.Domain.Cards;
using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;
using static MtgDecks.Domain.Tests.Decks.Cartas;

namespace MtgDecks.Domain.Tests.Decks;

public class CardWarningsTests
{
    private static Dictionary<string, string> Legalidade(string formato, string situacao) => new() { [formato] = situacao };

    private static IReadOnlyList<DeckIssue> Avisos(DeckFormat formato, DeckCardData[] cartas, params CardInfo[] dados) =>
        DeckRules.CardWarnings(formato, cartas, dados.ToDictionary(d => d.ScryfallId));

    [Theory]
    [InlineData("banned", "banned", "Black Lotus é banida no Legacy.")]
    [InlineData("not_legal", "not_legal", "Black Lotus não é legal no Legacy.")]
    public void Carta_banida_ou_nao_legal_gera_aviso(string situacao, string codigo, string mensagem)
    {
        var lotus = Carta("Black Lotus", 1);

        var aviso = Assert.Single(Avisos(DeckFormat.Legacy, [lotus], Info(lotus, Legalidade("legacy", situacao))));

        Assert.Equal((codigo, mensagem, "Black Lotus"), (aviso.Code, aviso.Message, aviso.CardName));
    }

    [Fact]
    public void No_Pauper_o_aviso_fala_de_impressao_comum()
    {
        var carta = Carta("Thoughtseize", 4);

        var aviso = Assert.Single(Avisos(DeckFormat.Pauper, [carta], Info(carta, Legalidade("pauper", "not_legal"))));

        Assert.Equal("Thoughtseize nunca teve impressão comum; não vale no Pauper.", aviso.Message);
    }

    [Fact]
    public void Restrita_no_Vintage_avisa_so_com_mais_de_uma_copia()
    {
        var uma = Carta("Sol Ring", 1);
        var duas = Carta("Sol Ring", 2);

        Assert.Empty(Avisos(DeckFormat.Vintage, [uma], Info(uma, Legalidade("vintage", "restricted"))));
        Assert.Equal("restricted", Assert.Single(Avisos(DeckFormat.Vintage, [duas], Info(duas, Legalidade("vintage", "restricted")))).Code);
    }

    [Fact]
    public void Carta_legal_nao_gera_aviso_e_Casual_nao_confere_legalidade()
    {
        var bolt = Carta("Lightning Bolt", 4);

        Assert.Empty(Avisos(DeckFormat.Modern, [bolt], Info(bolt, Legalidade("modern", "legal"))));
        Assert.Empty(Avisos(DeckFormat.Casual, [bolt], Info(bolt, Legalidade("modern", "banned"))));
    }

    [Fact]
    public void Carta_nao_conferida_na_Scryfall_avisa()
    {
        var carta = Carta("Carta Nova", 1, id: null) with { ScryfallId = null };

        var aviso = Assert.Single(DeckRules.CardWarnings(DeckFormat.Casual, [carta], new Dictionary<Guid, CardInfo>()));

        Assert.Equal("card_unverified", aviso.Code);
    }

    [Fact]
    public void Sem_dados_da_Scryfall_avisa_que_nao_conferiu_a_legalidade()
    {
        var aviso = Assert.Single(DeckRules.CardWarnings(DeckFormat.Modern, [Carta("Lightning Bolt", 4)], null));

        Assert.Equal("legality_unavailable", aviso.Code);
    }

    [Fact]
    public void Comandante_que_nao_e_criatura_lendaria_avisa()
    {
        var comandante = Carta("Sol Ring", 1, DeckZone.Commander);

        var avisos = Avisos(DeckFormat.Commander, [comandante], Info(comandante, Legalidade("commander", "legal"), podeSerComandante: false));

        Assert.Equal("invalid_commander", Assert.Single(avisos).Code);
    }

    [Fact]
    public void Carta_fora_da_identidade_do_comandante_avisa()
    {
        var legal = Legalidade("commander", "legal");
        var comandante = Carta("Krenko", 1, DeckZone.Commander, identidade: DeckColors.Red, comandante: true);
        var bolt = Carta("Lightning Bolt", 1, cores: DeckColors.Red);
        var counter = Carta("Counterspell", 1, cores: DeckColors.Blue);
        var montanha = Basico("Mountain", 30, DeckColors.Red);

        var avisos = Avisos(DeckFormat.Commander, [comandante, bolt, counter, montanha],
            Info(comandante, legal, podeSerComandante: true), Info(bolt, legal), Info(counter, legal), Info(montanha, legal));

        var aviso = Assert.Single(avisos);
        Assert.Equal(("outside_color_identity", "Counterspell"), (aviso.Code, aviso.CardName));
    }
}
