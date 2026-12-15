using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Formats;
using static MtgDecks.Domain.Tests.Decks.Cartas;

namespace MtgDecks.Domain.Tests.Decks;

public class DeckTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Dono = Guid.NewGuid();

    [Fact]
    public void Criar_guarda_contagens_cores_e_nome_sem_espacos()
    {
        var deck = Deck.Create(Dono, new DeckDetails("  Burn  ", "  ", DeckFormat.Modern, IsPublic: true),
            [Carta("Lightning Bolt", 4, cores: DeckColors.Red), Basico("Mountain", 20, DeckColors.Red), Carta("Lado", 3, DeckZone.Sideboard)], Agora);

        Assert.Equal("Burn", deck.Name);
        Assert.Null(deck.Description);
        Assert.Equal((24, 3, 0), (deck.MainCount, deck.SideboardCount, deck.CommanderCount));
        Assert.Equal(DeckColors.Red, deck.Colors);
        Assert.False(deck.IsComplete);
        Assert.Equal(3, deck.Cards.Count);
        Assert.All(deck.Cards, c => Assert.Equal(deck.Id, c.DeckId));
        Assert.Equal((Agora, Agora), (deck.CreatedAt, deck.UpdatedAt));
    }

    [Fact]
    public void Nao_cria_deck_que_passa_de_um_maximo()
    {
        var erro = Assert.Throws<DomainException>(() =>
            Deck.Create(Dono, new DeckDetails("Burn", null, DeckFormat.Modern, false), [Carta("Lightning Bolt", 5)], Agora));

        Assert.Contains("no máximo 4 cópias", erro.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Nao_cria_deck_sem_nome(string nome)
    {
        Assert.Throws<DomainException>(() => Deck.Create(Dono, new DeckDetails(nome, null, DeckFormat.Casual, false), [], Agora));
    }

    [Fact]
    public void Nao_aceita_a_mesma_carta_duas_vezes_na_mesma_zona()
    {
        Assert.Throws<DomainException>(() => Deck.Create(Dono, new DeckDetails("X", null, DeckFormat.Casual, false),
            [Carta("Lightning Bolt", 1), Carta("LIGHTNING BOLT", 1)], Agora));
    }

    [Fact]
    public void Atualizar_troca_as_cartas_e_a_data()
    {
        var deck = Deck.Create(Dono, new DeckDetails("Burn", null, DeckFormat.Modern, false), [Carta("Lightning Bolt", 4)], Agora);
        var depois = Agora.AddHours(1);

        deck.Update(new DeckDetails("Burn 2", "Mais rápido", DeckFormat.Legacy, true), [Basico("Mountain", 60)], depois);

        Assert.Equal(("Burn 2", "Mais rápido", DeckFormat.Legacy, true), (deck.Name, deck.Description, deck.Format, deck.IsPublic));
        Assert.Equal("Mountain", Assert.Single(deck.Cards).Name);
        Assert.True(deck.IsComplete);
        Assert.Equal((Agora, depois), (deck.CreatedAt, deck.UpdatedAt));
    }

    [Fact]
    public void Deck_privado_so_o_dono_ve()
    {
        var privado = Deck.Create(Dono, new DeckDetails("X", null, DeckFormat.Casual, false), [], Agora);
        var publico = Deck.Create(Dono, new DeckDetails("Y", null, DeckFormat.Casual, true), [], Agora);

        Assert.True(privado.IsVisibleTo(Dono));
        Assert.False(privado.IsVisibleTo(Guid.NewGuid()));
        Assert.False(privado.IsVisibleTo(null));
        Assert.True(publico.IsVisibleTo(null));
    }
}
