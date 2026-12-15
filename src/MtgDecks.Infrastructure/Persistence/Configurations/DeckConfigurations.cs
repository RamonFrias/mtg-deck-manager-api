using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MtgDecks.Domain.Decks;
using MtgDecks.Infrastructure.Identity;
using MySql.EntityFrameworkCore.Extensions;

namespace MtgDecks.Infrastructure.Persistence.Configurations;

internal sealed class DeckConfiguration : IEntityTypeConfiguration<Deck>
{
    public void Configure(EntityTypeBuilder<Deck> builder)
    {
        builder.ToTable("Decks");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();

        builder.Property(d => d.Name).HasMaxLength(DeckRules.NameMaxLength).IsRequired();
        builder.Property(d => d.Description).HasMaxLength(DeckRules.DescriptionMaxLength);
        builder.Property(d => d.Format).HasConversion<int>();
        builder.Property(d => d.Colors).HasConversion<int>();
        builder.Ignore(d => d.IsComplete);
        builder.Property(d => d.Version).IsConcurrencyToken();

        // O dono é um usuário do Identity, sem navegação no Domain. Restrict: excluir a conta não apaga decks em silêncio.
        builder.HasOne<AppUser>().WithMany().HasForeignKey(d => d.OwnerId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(d => d.Cards).WithOne().HasForeignKey(c => c.DeckId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(d => d.Cards).UsePropertyAccessMode(PropertyAccessMode.Field).HasField("_cards");

        builder.HasIndex(d => new { d.OwnerId, d.UpdatedAt });
        builder.HasIndex(d => new { d.IsPublic, d.UpdatedAt }); // lista da comunidade, mais recentes primeiro
    }
}

internal sealed class DeckCardConfiguration : IEntityTypeConfiguration<DeckCard>
{
    public void Configure(EntityTypeBuilder<DeckCard> builder)
    {
        builder.ToTable("DeckCards");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        // Sem diferenciar maiúsculas, mas diferenciando acentos: a mesma comparação que o Domain usa para juntar linhas.
        builder.Property(c => c.Name).HasMaxLength(DeckRules.CardNameMaxLength).IsRequired().ForMySQLHasCollation("utf8mb4_0900_as_ci");
        builder.Property(c => c.Zone).HasConversion<int>();
        builder.Property(c => c.Colors).HasConversion<int>();
        builder.Property(c => c.ColorIdentity).HasConversion<int>();

        builder.HasIndex(c => new { c.DeckId, c.Name, c.Zone }).IsUnique();
    }
}
