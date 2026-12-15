namespace MtgDecks.Domain.Decks;

/// <summary>Onde a carta fica no deck. O comandante tem zona própria e conta nas 100 cartas do Commander (ADR 0009).</summary>
public enum DeckZone
{
    Main = 1,
    Sideboard = 2,
    Commander = 3,
}
