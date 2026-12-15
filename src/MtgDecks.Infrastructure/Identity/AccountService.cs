using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MtgDecks.Domain.Users;
using MySql.Data.MySqlClient;

namespace MtgDecks.Infrastructure.Identity;

public sealed record AccountInfo(Guid Id, string UserName, string Email, bool EmailConfirmed);

/// <summary>Resultado do cadastro. Os erros vêm por campo (userName, email, password), prontos para a tela.</summary>
public sealed record RegisterResult(AccountInfo? Account, IReadOnlyDictionary<string, string[]> Errors, bool IsConflict)
{
    public static RegisterResult Invalid(IReadOnlyDictionary<string, string[]> errors, bool isConflict = false) =>
        new(null, errors, isConflict);
}

/// <summary>Resultado da conferência de usuário e senha.</summary>
public enum CredentialStatus
{
    /// <summary>Usuário inexistente, senha errada ou conta bloqueada: o motivo não é revelado (ADR 0007).</summary>
    Invalid,

    /// <summary>Senha certa, mas o e-mail ainda não foi confirmado (ADR 0013). Só é dito a quem acertou a senha.</summary>
    EmailNotConfirmed,

    Valid,
}

/// <summary>Usuário e senha conferidos. <see cref="User"/> só vem quando <see cref="Status"/> é <see cref="CredentialStatus.Valid"/>.</summary>
public sealed record CredentialCheck(CredentialStatus Status, AppUser? User)
{
    public static readonly CredentialCheck Invalid = new(CredentialStatus.Invalid, null);
    public static readonly CredentialCheck EmailNotConfirmed = new(CredentialStatus.EmailNotConfirmed, null);
}

/// <summary>Resultado do login. <see cref="Account"/> só vem quando <see cref="Status"/> é <see cref="CredentialStatus.Valid"/>.</summary>
public sealed record LoginResult(CredentialStatus Status, AccountInfo? Account);

/// <summary>
/// Cadastro, login, logout e confirmação de e-mail sobre o Identity (ADR 0003, 0007 e 0013). Fica na Infrastructure, e não atrás de uma
/// interface na Application, porque é autenticação de framework, não regra de negócio: a única regra (o formato
/// de nome, senha e e-mail) está no Domain, em <see cref="AccountRules"/>.
/// </summary>
public sealed class AccountService(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IPasswordHasher<AppUser> hasher,
    EmailConfirmationService confirmation)
{
    public const string UserNameField = "userName";
    public const string EmailField = "email";
    public const string PasswordField = "password";

    private const int MySqlDuplicateKey = 1062;

    // Hash conferido quando não há senha de verdade para conferir (usuário inexistente ou conta bloqueada), para o
    // tempo de resposta do login não revelar o motivo da falha. Calculado uma vez, antes do primeiro login.
    private static readonly AppUser s_dummyUser = new();
    private static readonly string s_dummyHash = new PasswordHasher<AppUser>().HashPassword(s_dummyUser, Guid.NewGuid().ToString());

    // Um login por vez para o mesmo usuário. Em paralelo, as tentativas erradas se perdiam no ConcurrencyStamp do
    // Identity e o bloqueio de 5 tentativas não acontecia. 64 faixas fixas: memória constante, sem limpeza; dois
    // usuários na mesma faixa só esperam um pelo outro. Vale para uma instância da API (ADR 0007).
    private static readonly SemaphoreSlim[] s_loginLocks = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    /// <summary>
    /// Cria a conta com o e-mail ainda não confirmado e envia o código de confirmação. Não abre sessão: a conta só
    /// entra depois de confirmar o e-mail (ADR 0013).
    /// </summary>
    public async Task<RegisterResult> RegisterAsync(string? userName, string? email, string? password, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        AddErrors(errors, UserNameField, AccountRules.ValidateUserName(userName));
        AddErrors(errors, EmailField, AccountRules.ValidateEmail(email));
        AddErrors(errors, PasswordField, AccountRules.ValidatePassword(password));
        if (errors.Count > 0)
        {
            return RegisterResult.Invalid(errors);
        }

        var user = new AppUser
        {
            UserName = AccountRules.NormalizeUserName(userName),
            Email = AccountRules.NormalizeEmail(email),
        };

        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, password!);
        }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: MySqlDuplicateKey })
        {
            // Dois cadastros simultâneos com o mesmo nome ou e-mail: o índice único do banco barrou o segundo.
            // Qualquer outra falha do banco segue como erro (500), e não como conflito.
            var duplicates = await DuplicatesAsync(user);
            if (duplicates.Count == 0)
            {
                throw;
            }
            return RegisterResult.Invalid(duplicates, isConflict: true);
        }

        if (!result.Succeeded)
        {
            var isConflict = result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateUserName) or nameof(IdentityErrorDescriber.DuplicateEmail));
            return RegisterResult.Invalid(ByField(result.Errors), isConflict);
        }

        // Se o código não for gravado (falha do banco ou requisição cancelada), a conta fica sem código e a pessoa
        // pede outro pelo reenvio.
        await confirmation.IssueAsync(user, cancellationToken);
        return new RegisterResult(ToInfo(user), new Dictionary<string, string[]>(), IsConflict: false);
    }

    /// <summary>Login por cookie (web): confere a senha com as proteções de <see cref="CheckCredentialsAsync"/> e cria a sessão.</summary>
    public async Task<LoginResult> LoginAsync(string? userName, string? password, bool rememberMe)
    {
        var check = await CheckCredentialsAsync(userName, password);
        if (check.User is not { } user)
        {
            return new LoginResult(check.Status, null);
        }

        // O mesmo que o PasswordSignInAsync faz depois de conferir a senha (o app não usa dois fatores).
        await signIn.SignInWithClaimsAsync(user, rememberMe, [new Claim("amr", "pwd")]);
        return new LoginResult(CredentialStatus.Valid, ToInfo(user));
    }

    /// <summary>
    /// Confere usuário e senha sem criar sessão: serve ao login por cookie e ao token do app mobile (ADR 0010).
    /// Falha sem dizer o motivo (usuário inexistente, senha errada ou conta bloqueada), conta a tentativa errada para
    /// o bloqueio, recusa senha acima do máximo sem calcular hash e faz um login por vez por usuário. E-mail não
    /// confirmado só aparece depois da senha certa, para não revelar nada a quem não a sabe (ADR 0013).
    /// </summary>
    public async Task<CredentialCheck> CheckCredentialsAsync(string? userName, string? password)
    {
        password ??= string.Empty;

        // Senha maior que o máximo nunca foi aceita no cadastro; recusa sem calcular hash (evita negação de serviço).
        var name = AccountRules.NormalizeUserName(userName);
        if (name.Length == 0 || password.Length > AccountRules.PasswordMaxLength)
        {
            return CredentialCheck.Invalid;
        }

        var gate = s_loginLocks[(users.NormalizeName(name).GetHashCode() & int.MaxValue) % s_loginLocks.Length];
        await gate.WaitAsync();
        try
        {
            // Carregado dentro da trava, para o contador de tentativas erradas estar atualizado.
            var user = await users.FindByNameAsync(name);
            if (user is null || await users.IsLockedOutAsync(user))
            {
                hasher.VerifyHashedPassword(s_dummyUser, s_dummyHash, password);
                return CredentialCheck.Invalid;
            }

            // O que o SignInManager.CheckPasswordSignInAsync faz, mas com a senha antes da confirmação do e-mail: com
            // RequireConfirmedEmail, ele recusaria a conta não confirmada antes de conferir a senha, e a resposta
            // diferente revelaria a qualquer um que a conta existe e não foi confirmada.
            if (!await users.CheckPasswordAsync(user, password))
            {
                await users.AccessFailedAsync(user); // 5 erros bloqueiam a conta (ADR 0007)
                return CredentialCheck.Invalid;
            }

            await users.ResetAccessFailedCountAsync(user);
            return await signIn.CanSignInAsync(user)
                ? new CredentialCheck(CredentialStatus.Valid, user)
                : CredentialCheck.EmailNotConfirmed;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Confirma o e-mail pelo código e abre a sessão por cookie, como um login sem "lembrar de mim". Devolve null sem
    /// dizer o motivo (usuário inexistente, já confirmado, código errado, expirado ou esgotado).
    /// </summary>
    public async Task<AccountInfo?> ConfirmEmailAsync(string? userName, string? code, CancellationToken cancellationToken)
    {
        var user = await confirmation.ConfirmAsync(userName, code, cancellationToken);
        if (user is null)
        {
            return null;
        }

        await signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim("amr", "otp")]);
        return ToInfo(user);
    }

    /// <summary>Reenvia o código, se a conta existe, não está confirmada e já passou o intervalo mínimo. Não diz se enviou.</summary>
    public Task ResendConfirmationAsync(string? userName, CancellationToken cancellationToken) =>
        confirmation.ResendAsync(userName, cancellationToken);

    public Task LogoutAsync() => signIn.SignOutAsync();

    /// <summary>O usuário logado, ou null se o cookie não vale mais (por exemplo, a conta deixou de existir).</summary>
    public async Task<AccountInfo?> GetCurrentAsync(ClaimsPrincipal principal)
    {
        var user = await users.GetUserAsync(principal);
        return user is null ? null : ToInfo(user);
    }

    private async Task<Dictionary<string, string[]>> DuplicatesAsync(AppUser user)
    {
        var errors = new Dictionary<string, string[]>();
        if (await users.FindByNameAsync(user.UserName!) is not null)
        {
            errors[UserNameField] = [users.ErrorDescriber.DuplicateUserName(user.UserName!).Description];
        }
        if (await users.FindByEmailAsync(user.Email!) is not null)
        {
            errors[EmailField] = [users.ErrorDescriber.DuplicateEmail(user.Email!).Description];
        }
        return errors;
    }

    private static Dictionary<string, string[]> ByField(IEnumerable<IdentityError> errors) =>
        errors
            .GroupBy(e => FieldOf(e.Code))
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).Distinct().ToArray());

    private static string FieldOf(string code) => code switch
    {
        _ when code.Contains("UserName", StringComparison.Ordinal) => UserNameField,
        _ when code.Contains("Email", StringComparison.Ordinal) => EmailField,
        _ when code.StartsWith("Password", StringComparison.Ordinal) => PasswordField,
        _ => string.Empty,
    };

    private static void AddErrors(Dictionary<string, string[]> errors, string field, IReadOnlyList<string> messages)
    {
        if (messages.Count > 0)
        {
            errors[field] = [.. messages];
        }
    }

    private static AccountInfo ToInfo(AppUser user) => new(user.Id, user.UserName!, user.Email!, user.EmailConfirmed);
}
