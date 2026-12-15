using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MtgDecks.Application.Users;
using MtgDecks.Domain.Users;
using MtgDecks.Infrastructure.Persistence;
using MySql.Data.MySqlClient;

namespace MtgDecks.Infrastructure.Identity;

/// <summary>
/// Confirmação de e-mail por código (ADR 0013). As regras (tamanho, validade, tentativas, intervalo de reenvio) são
/// do Domain, em <see cref="EmailConfirmationCode"/>; aqui ficam o hash, a gravação atômica e o envio.
/// </summary>
/// <remarks>
/// O código nunca é gravado: o banco guarda o HMAC-SHA256 dele com o id do usuário como chave, comparado em tempo
/// constante. Nenhum método diz por que falhou (usuário inexistente, já confirmado, código errado, expirado ou
/// esgotado): quem chama responde sempre do mesmo jeito.
/// </remarks>
public sealed class EmailConfirmationService(
    AppDbContext db,
    UserManager<AppUser> users,
    IConfirmationCodeSender sender,
    TimeProvider clock)
{
    /// <summary>Tamanho do HMAC-SHA256 gravado.</summary>
    public const int HashLength = HMACSHA256.HashSizeInBytes;

    private const int MySqlDuplicateKey = 1062;

    /// <summary>Primeiro código da conta, logo depois do cadastro.</summary>
    public async Task IssueAsync(AppUser user, CancellationToken cancellationToken)
    {
        var code = EmailConfirmationCode.NewCode();
        var issued = EmailConfirmationCode.Issue(user.Id, Hash(user.Id, code), clock.GetUtcNow());

        db.EmailConfirmationCodes.Add(issued);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(issued).State = EntityState.Detached;

        await SendAsync(user, code, cancellationToken);
    }

    /// <summary>
    /// Envia um código novo, que invalida o anterior, se a conta existe, não está confirmada e já passou o intervalo
    /// mínimo desde o último envio. Nos outros casos não faz nada, sem dizer por quê.
    /// </summary>
    public async Task ResendAsync(string? userName, CancellationToken cancellationToken)
    {
        var user = await FindUnconfirmedAsync(userName);
        if (user is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var current = await FindCodeAsync(user.Id, cancellationToken);
        if (current is not null && !current.CanResend(now))
        {
            return;
        }

        var code = EmailConfirmationCode.NewCode();
        var issued = EmailConfirmationCode.Issue(user.Id, Hash(user.Id, code), now);
        if (!await ReplaceAsync(current, issued, cancellationToken))
        {
            return; // outro reenvio simultâneo ganhou; o código dele é o que vale
        }

        await SendAsync(user, code, cancellationToken);
    }

    /// <summary>
    /// Confere o código e, se bater, marca o e-mail como confirmado e apaga o código. Devolve o usuário confirmado, ou
    /// null sem dizer o motivo. Conta já confirmada não tem mais código: qualquer código dá null.
    /// </summary>
    public async Task<AppUser?> ConfirmAsync(string? userName, string? code, CancellationToken cancellationToken)
    {
        var value = EmailConfirmationCode.Normalize(code);
        if (!EmailConfirmationCode.IsWellFormed(value))
        {
            return null;
        }

        var user = await FindUnconfirmedAsync(userName);
        if (user is null)
        {
            return null;
        }

        var current = await FindCodeAsync(user.Id, cancellationToken);
        if (current is null || !current.CanBeChecked(clock.GetUtcNow()))
        {
            return null;
        }

        // A tentativa conta antes da comparação, num UPDATE condicional: tentativas simultâneas não se perdem (cada
        // uma consome uma das 5), e a que passaria do limite não chega a comparar. O hash na condição garante que a
        // tentativa é contra este código, e não contra um que um reenvio acabou de gravar.
        var claimed = await db.EmailConfirmationCodes
            .Where(c => c.UserId == user.Id && c.CodeHash == current.CodeHash && c.Attempts < EmailConfirmationCode.MaxAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), cancellationToken);
        if (claimed == 0 || !CryptographicOperations.FixedTimeEquals(Hash(user.Id, value), current.CodeHash))
        {
            return null;
        }

        // Gravado direto (e não pelo UserManager.UpdateAsync): um login errado simultâneo muda o contador de
        // tentativas e o ConcurrencyStamp, e o UpdateAsync falharia depois de o código já ter sido aceito.
        db.Entry(user).State = EntityState.Detached;
        var stamp = Guid.NewGuid().ToString();
        await db.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, true).SetProperty(u => u.ConcurrencyStamp, stamp), cancellationToken);
        await db.EmailConfirmationCodes.Where(c => c.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);

        user.EmailConfirmed = true;
        user.ConcurrencyStamp = stamp;
        return user;
    }

    private async Task<AppUser?> FindUnconfirmedAsync(string? userName)
    {
        var name = AccountRules.NormalizeUserName(userName);
        if (name.Length == 0)
        {
            return null;
        }

        var user = await users.FindByNameAsync(name);
        return user is { EmailConfirmed: false } ? user : null;
    }

    private Task<EmailConfirmationCode?> FindCodeAsync(Guid userId, CancellationToken cancellationToken) =>
        db.EmailConfirmationCodes.AsNoTracking().SingleOrDefaultAsync(c => c.UserId == userId, cancellationToken);

    /// <summary>Grava o código novo no lugar do atual. false se outro reenvio simultâneo gravou antes.</summary>
    private async Task<bool> ReplaceAsync(EmailConfirmationCode? current, EmailConfirmationCode issued, CancellationToken cancellationToken)
    {
        if (current is null)
        {
            // Conta sem código (o envio do cadastro não chegou a ser gravado): cria. Dois reenvios simultâneos
            // esbarram na chave primária, e só um grava.
            db.EmailConfirmationCodes.Add(issued);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: MySqlDuplicateKey })
            {
                return false;
            }
            finally
            {
                db.Entry(issued).State = EntityState.Detached;
            }
        }

        // Troca só se o código ainda é o que foi lido: de dois reenvios simultâneos, só um passa.
        var replaced = await db.EmailConfirmationCodes
            .Where(c => c.UserId == current.UserId && c.CodeHash == current.CodeHash)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.CodeHash, issued.CodeHash)
                .SetProperty(c => c.SentAt, issued.SentAt)
                .SetProperty(c => c.ExpiresAt, issued.ExpiresAt)
                .SetProperty(c => c.Attempts, 0), cancellationToken);
        return replaced == 1;
    }

    private Task SendAsync(AppUser user, string code, CancellationToken cancellationToken) =>
        sender.SendAsync(new ConfirmationCodeMessage(user.UserName!, user.Email!, code, EmailConfirmationCode.Lifetime), cancellationToken);

    /// <summary>HMAC-SHA256 do código com o id do usuário como chave: o mesmo código em contas diferentes dá hashes diferentes.</summary>
    internal static byte[] Hash(Guid userId, string code) =>
        HMACSHA256.HashData(userId.ToByteArray(), Encoding.ASCII.GetBytes(code));
}
