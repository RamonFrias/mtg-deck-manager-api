using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;
using static MtgDecks.Domain.Tests.Decks.Cartas;

namespace MtgDecks.Domain.Tests.Decks;

public class DeckRulesTests
{
    private static DeckValidation Validar(DeckFormat formato, IEnumerable<DeckCardData> cartas) =>
        DeckRules.Validate(formato, [.. cartas]);

    private static IEnumerable<string> Codigos(IEnumerable<DeckIssue> problemas) => problemas.Select(p => p.Code);

    // ---------- formatos de 60 ----------

    [Theory]
    [InlineData(DeckFormat.Standard)]
    [InlineData(DeckFormat.Modern)]
    [InlineData(DeckFormat.Pauper)]
    public void Abaixo_do_minimo_salva_com_aviso_de_deck_incompleto(DeckFormat formato)
    {
        var resultado = Validar(formato, Principal(59));

        Assert.True(resultado.IsValid);
        Assert.Equal(["below_min"], Codigos(resultado.Warnings));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    [InlineData(250)]
    public void Formato_de_60_nao_tem_maximo(int total)
    {
        var resultado = Validar(DeckFormat.Modern, Principal(total));

        Assert.True(resultado.IsValid);
        Assert.Empty(resultado.Warnings);
    }

    [Fact]
    public void Sideboard_de_15_passa_e_de_16_bloqueia()
    {
        Assert.True(Validar(DeckFormat.Legacy, Principal(60).Append(Carta("Lado", 4, DeckZone.Sideboard)).Concat(Diferentes(11, DeckZone.Sideboard))).IsValid);

        var resultado = Validar(DeckFormat.Legacy, Principal(60).Concat(Diferentes(16, DeckZone.Sideboard)));

        Assert.Equal(["sideboard_over_max"], Codigos(resultado.Errors));
    }

    [Fact]
    public void Quatro_copias_passam_e_cinco_bloqueiam()
    {
        Assert.True(Validar(DeckFormat.Modern, Principal(56).Append(Carta("Lightning Bolt", 4))).IsValid);

        var resultado = Validar(DeckFormat.Modern, Principal(55).Append(Carta("Lightning Bolt", 5)));

        var erro = Assert.Single(resultado.Errors);
        Assert.Equal(("too_many_copies", "Lightning Bolt"), (erro.Code, erro.CardName));
        Assert.Equal("Lightning Bolt: no máximo 4 cópias; tem 5.", erro.Message);
    }

    [Fact]
    public void Copias_somam_deck_principal_e_sideboard_sem_diferenciar_maiusculas()
    {
        var resultado = Validar(DeckFormat.Modern,
            Principal(57).Append(Carta("Lightning Bolt", 3)).Append(Carta("lightning bolt", 2, DeckZone.Sideboard)));

        Assert.Equal(["too_many_copies"], Codigos(resultado.Errors));
    }

    [Fact]
    public void Basicos_e_cartas_de_qualquer_numero_nao_tem_limite()
    {
        var resultado = Validar(DeckFormat.Modern,
        [
            Basico("Mountain", 20),
            Basico("Snow-Covered Forest", 10),
            Carta("Relentless Rats", 30, qualquerNumero: true),
        ]);

        Assert.True(resultado.IsValid);
    }

    [Fact]
    public void Comandante_fora_do_Commander_bloqueia()
    {
        var resultado = Validar(DeckFormat.Modern, Principal(60).Append(Carta("Atraxa", 1, DeckZone.Commander)));

        Assert.Equal(["commander_not_allowed"], Codigos(resultado.Errors));
    }

    [Fact]
    public void Devolve_todos_os_erros_de_uma_vez()
    {
        var resultado = Validar(DeckFormat.Modern,
            Principal(55).Append(Carta("Lightning Bolt", 5)).Concat(Diferentes(16, DeckZone.Sideboard)));

        Assert.Equal(["sideboard_over_max", "too_many_copies"], Codigos(resultado.Errors));
    }

    // ---------- Commander ----------

    private static IEnumerable<DeckCardData> Commander(int principal) =>
        Diferentes(principal).Append(Carta("Atraxa", 1, DeckZone.Commander, comandante: true));

    [Fact]
    public void Commander_com_99_mais_o_comandante_e_valido_e_completo()
    {
        var resultado = Validar(DeckFormat.Commander, Commander(99));

        Assert.True(resultado.IsValid);
        Assert.Empty(resultado.Warnings);
        Assert.True(DeckRules.IsComplete(DeckFormat.Commander, 99, 1));
    }

    [Fact]
    public void Commander_com_101_bloqueia_e_com_99_avisa()
    {
        Assert.Equal(["main_over_max"], Codigos(Validar(DeckFormat.Commander, Commander(100)).Errors));

        var incompleto = Validar(DeckFormat.Commander, Commander(98));
        Assert.True(incompleto.IsValid);
        Assert.Equal(["below_min"], Codigos(incompleto.Warnings));
    }

    [Fact]
    public void Commander_e_singleton_exceto_basicos()
    {
        Assert.True(Validar(DeckFormat.Commander, Diferentes(69).Append(Basico("Forest", 30)).Append(Carta("Atraxa", 1, DeckZone.Commander))).IsValid);

        var resultado = Validar(DeckFormat.Commander, Diferentes(97).Append(Carta("Sol Ring", 2)).Append(Carta("Atraxa", 1, DeckZone.Commander)));

        var erro = Assert.Single(resultado.Errors);
        Assert.Equal("too_many_copies", erro.Code);
        Assert.Contains("só aceita 1 cópia", erro.Message);
    }

    [Fact]
    public void Commander_nao_tem_sideboard()
    {
        var resultado = Validar(DeckFormat.Commander, Commander(99).Append(Carta("Lado", 1, DeckZone.Sideboard)));

        Assert.Equal(["sideboard_not_allowed"], Codigos(resultado.Errors));
    }

    [Fact]
    public void Commander_sem_comandante_avisa_e_com_dois_bloqueia()
    {
        Assert.Contains("missing_commander", Codigos(Validar(DeckFormat.Commander, Diferentes(100)).Warnings));

        var dois = Validar(DeckFormat.Commander, Diferentes(98).Append(Carta("A", 1, DeckZone.Commander)).Append(Carta("B", 1, DeckZone.Commander)));
        Assert.Equal(["too_many_commanders"], Codigos(dois.Errors));
    }

    // ---------- Limitado e Casual ----------

    [Fact]
    public void Limitado_tem_minimo_40_e_nada_mais()
    {
        Assert.Equal(["below_min"], Codigos(Validar(DeckFormat.Limited, Diferentes(39)).Warnings));

        var resultado = Validar(DeckFormat.Limited, [Carta("Comum", 40), Carta("Lado", 100, DeckZone.Sideboard)]);
        Assert.True(resultado.IsValid);
        Assert.Empty(resultado.Warnings);
    }

    [Fact]
    public void Casual_nao_tem_regras()
    {
        var resultado = Validar(DeckFormat.Casual, [Carta("Uma", 1), Carta("Outra", 200), Carta("Lado", 200, DeckZone.Sideboard)]);

        Assert.True(resultado.IsValid);
        Assert.Empty(resultado.Warnings);
    }

    // ---------- cores ----------

    [Fact]
    public void Cores_vem_das_cartas_do_deck_principal_e_terrenos_nao_pintam()
    {
        var cores = DeckRules.ComputeColors(DeckFormat.Modern,
        [
            Carta("Lightning Bolt", 4, cores: DeckColors.Red),
            Carta("Counterspell", 4, cores: DeckColors.Blue),
            Basico("Swamp", 10, DeckColors.Black),
            Carta("Thoughtseize", 2, DeckZone.Sideboard, cores: DeckColors.Black),
        ]);

        Assert.Equal(DeckColors.Blue | DeckColors.Red, cores);
    }

    [Fact]
    public void No_Commander_a_cor_e_a_identidade_do_comandante()
    {
        var cores = DeckRules.ComputeColors(DeckFormat.Commander,
        [
            Carta("Sol Ring", 1),
            Carta("Atraxa", 1, DeckZone.Commander, cores: DeckColors.White, identidade: DeckColors.White | DeckColors.Blue | DeckColors.Black | DeckColors.Green),
        ]);

        Assert.Equal(DeckColors.White | DeckColors.Blue | DeckColors.Black | DeckColors.Green, cores);
    }

    [Fact]
    public void Deck_so_de_artefatos_e_terrenos_e_incolor()
    {
        Assert.Equal(DeckColors.Colorless, DeckRules.ComputeColors(DeckFormat.Casual, [Carta("Sol Ring", 1), Basico("Wastes", 10)]));
    }

    // ---------- nome e descrição ----------

    [Fact]
    public void Nome_obrigatorio_ate_100_caracteres_e_descricao_ate_2000()
    {
        Assert.NotEmpty(DeckRules.ValidateName(DeckRules.NormalizeName("   ")));
        Assert.Empty(DeckRules.ValidateName(new string('a', 100)));
        Assert.NotEmpty(DeckRules.ValidateName(new string('a', 101)));
        Assert.Empty(DeckRules.ValidateDescription(new string('a', 2000)));
        Assert.NotEmpty(DeckRules.ValidateDescription(new string('a', 2001)));
        Assert.Null(DeckRules.NormalizeDescription("  "));
    }
}
