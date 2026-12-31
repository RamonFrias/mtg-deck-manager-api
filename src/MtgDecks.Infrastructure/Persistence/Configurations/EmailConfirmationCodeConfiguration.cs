using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MtgDecks.Domain.Users;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Infrastructure.Persistence.Configurations;

internal sealed class EmailConfirmationCodeConfiguration : IEntityTypeConfiguration<EmailConfirmationCode>
{
    public void Configure(EntityTypeBuilder<EmailConfirmationCode> builder)
    {
        builder.ToTable("EmailConfirmationCodes");

        // Um código pendente por usuário: o código novo substitui o anterior na mesma linha (ADR 0013).
        builder.HasKey(c => c.UserId);

        // HMAC-SHA256 do código: binary(32), comparado byte a byte.
        builder.Property(c => c.CodeHash).HasMaxLength(EmailConfirmationService.HashLength).IsFixedLength();

        // Sem navegação: o código só conhece o id do usuário. Excluir a conta apaga o código pendente.
        builder.HasOne<AppUser>().WithOne().HasForeignKey<EmailConfirmationCode>(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
