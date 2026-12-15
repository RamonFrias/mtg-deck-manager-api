using MtgDecks.Domain.Decks;
using static MtgDecks.Domain.Tests.Decks.Cartas;

namespace MtgDecks.Domain.Tests.Decks;

public class ArenaDeckListTests
{
    [Fact]
    public void Le_as_secoes_do_Arena_e_ignora_colecao_numero_e_companheiro()
    {
        const string texto = """
            About
            Name Mono Red

            Commander
            1 Krenko, Mob Boss (RVR) 112

            Deck
            4 Lightning Bolt (M10) 146
            20 Mountain (M21) 275 *F*
            2x Delver of Secrets

            Companion
            1 Lurrus of the Dream-Den (IKO) 226

            Sideboard
            2 Pyroblast (ICE) 212
            1 Lurrus of the Dream-Den (IKO) 226
            """;

        var resultado = ArenaDeckList.Parse(texto);

        Assert.Empty(resultado.Errors);
        Assert.Equal("Mono Red", resultado.DeckName);
        Assert.Equal(
        [
            new ArenaDeckList.Line("Krenko, Mob Boss", 1, DeckZone.Commander),
            new ArenaDeckList.Line("Lightning Bolt", 4, DeckZone.Main),
            new ArenaDeckList.Line("Mountain", 20, DeckZone.Main),
            new ArenaDeckList.Line("Delver of Secrets", 2, DeckZone.Main),
            new ArenaDeckList.Line("Pyroblast", 2, DeckZone.Sideboard),
            new ArenaDeckList.Line("Lurrus of the Dream-Den", 1, DeckZone.Sideboard),
        ], resultado.Lines);
    }

    [Fact]
    public void Sem_secoes_a_linha_em_branco_separa_o_sideboard()
    {
        var resultado = ArenaDeckList.Parse("4 Lightning Bolt\r\n56 Mountain\r\n\r\n3 Counterspell\r\n");

        Assert.Equal([DeckZone.Main, DeckZone.Main, DeckZone.Sideboard], resultado.Lines.Select(l => l.Zone));
    }

    [Fact]
    public void Nome_com_virgula_parenteses_ausentes_e_barras_e_lido_inteiro()
    {
        var resultado = ArenaDeckList.Parse("1 Atraxa, Praetors' Voice\n1 Fire // Ice (MH2) 290");

        Assert.Equal(["Atraxa, Praetors' Voice", "Fire // Ice"], resultado.Lines.Select(l => l.Name));
    }

    [Fact]
    public void Linhas_que_nao_entende_viram_erros_com_o_numero_da_linha()
    {
        var resultado = ArenaDeckList.Parse("Deck\nquatro Lightning Bolt\n0 Mountain\n4 Lightning Bolt");

        Assert.Equal(2, resultado.Errors.Count);
        Assert.StartsWith("Linha 2:", resultado.Errors[0]);
        Assert.StartsWith("Linha 3:", resultado.Errors[1]);
        Assert.Single(resultado.Lines);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Deck\n\n// comentário")]
    public void Lista_vazia_e_erro(string texto)
    {
        Assert.Equal(["A lista não tem nenhuma carta."], ArenaDeckList.Parse(texto).Errors);
    }

    [Fact]
    public void Exporta_por_secao_em_ordem_alfabetica()
    {
        var texto = ArenaDeckList.Format(
        [
            Basico("Mountain", 20),
            Carta("Lightning Bolt", 4),
            Carta("Pyroblast", 2, DeckZone.Sideboard),
            Carta("Krenko, Mob Boss", 1, DeckZone.Commander),
        ], _ => "normal");

        Assert.Equal("Commander\n1 Krenko, Mob Boss\n\nDeck\n4 Lightning Bolt\n20 Mountain\n\nSideboard\n2 Pyroblast\n", texto);
    }

    [Theory]
    [InlineData("Delver of Secrets // Insectile Aberration", "transform", "Delver of Secrets")]
    [InlineData("Bonecrusher Giant // Stomp", "adventure", "Bonecrusher Giant")]
    [InlineData("Fire // Ice", "split", "Fire // Ice")]
    [InlineData("Delver of Secrets // Insectile Aberration", null, "Delver of Secrets // Insectile Aberration")]
    [InlineData("Lightning Bolt", "normal", "Lightning Bolt")]
    public void Nome_no_Arena_depende_do_layout(string nome, string? layout, string esperado)
    {
        Assert.Equal(esperado, ArenaDeckList.ArenaName(nome, layout));
    }

    [Fact]
    public void Exportar_e_importar_de_novo_da_as_mesmas_linhas()
    {
        DeckCardData[] cartas = [Carta("Lightning Bolt", 4), Basico("Mountain", 56), Carta("Pyroblast", 2, DeckZone.Sideboard)];

        var lido = ArenaDeckList.Parse(ArenaDeckList.Format(cartas, _ => null));

        Assert.Equal(cartas.Select(c => (c.Name, c.Quantity, c.Zone)).OrderBy(x => x.Name),
            lido.Lines.Select(l => (l.Name, l.Quantity, l.Zone)).OrderBy(x => x.Name));
    }
}
