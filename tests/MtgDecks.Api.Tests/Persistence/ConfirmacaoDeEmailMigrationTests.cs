using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MtgDecks.Infrastructure.Persistence;
using MySql.Data.MySqlClient;

namespace MtgDecks.Api.Tests.Persistence;

/// <summary>A migration da confirmação de e-mail (ADR 0013) marca como confirmadas as contas que já existiam.</summary>
public class ConfirmacaoDeEmailMigrationTests(MySqlFixture db)
{
    private const string MigrationAnterior = "20261215142535_CriaRefreshTokens";

    [Fact]
    public async Task Contas_criadas_antes_da_migration_ficam_confirmadas()
    {
        var ct = TestContext.Current.CancellationToken;
        // Um banco só deste teste, no mesmo container, criado pelo root (o usuário comum só enxerga o banco "test").
        var connectionString = new MySqlConnectionStringBuilder(db.ConnectionString)
        {
            UserID = "root",
            Database = $"migracao_{Guid.NewGuid():N}",
        }.ConnectionString;
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseMySQL(connectionString).Options);
        var migrator = context.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync(MigrationAnterior, ct);
            var id = Guid.NewGuid().ToString();
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO Users (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed,
                                   PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
                VALUES ({id}, 'conta-antiga', 'CONTA-ANTIGA', 'antiga@exemplo.com', 'ANTIGA@EXEMPLO.COM', FALSE,
                        FALSE, FALSE, TRUE, 0)
                """, ct);

            await migrator.MigrateAsync(cancellationToken: ct);

            var confirmada = await context.Database
                .SqlQuery<bool>($"SELECT EmailConfirmed AS Value FROM Users WHERE Id = {id}")
                .SingleAsync(ct);
            Assert.True(confirmada);
        }
        finally
        {
            await context.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
