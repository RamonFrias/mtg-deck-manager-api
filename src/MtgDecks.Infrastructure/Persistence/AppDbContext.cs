using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MtgDecks.Domain.Decks;
using MtgDecks.Domain.Users;
using MtgDecks.Infrastructure.Identity;

namespace MtgDecks.Infrastructure.Persistence;

/// <summary>
/// Contexto do EF Core. Herda o modelo de usuários do Identity sem as tabelas de papéis (roles), que o app
/// ainda não usa; se surgir um papel de administrador, troca-se para IdentityDbContext numa migration nova.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityUserContext<AppUser, Guid>(options)
{
    public DbSet<Deck> Decks => Set<Deck>();

    /// <summary>Refresh tokens do app mobile (ADR 0010).</summary>
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>Códigos de confirmação de e-mail pendentes (ADR 0013).</summary>
    public DbSet<EmailConfirmationCode> EmailConfirmationCodes => Set<EmailConfirmationCode>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
