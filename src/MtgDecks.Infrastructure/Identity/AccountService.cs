using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MtgDecks.Domain.Users;
using MySql.Data.MySqlClient;

namespace MtgDecks.Infrastructure.Identity;

public sealed record AccountInfo(Guid Id, string UserName, string Email);

/// <summary>Resultado do cadastro. Os erros vêm por campo (userName, email, password), prontos para a tela.</summary>
public sealed record RegisterResult(AccountInfo? Account, IReadOnlyDictionary<string, string[]> Errors, bool IsConflict)
{
    public static RegisterResult Invalid(IReadOnlyDictionary<string, string[]> errors, bool isConflict = false) =>
        new(null, errors, isConflict);
}

/// <summary>Resultado do login. Falha não diz o motivo (usuário inexistente, senha errada ou conta bloqueada).</summary>
public sealed record LoginResult(AccountInfo? Account)
{
    public bool Succeeded => Account is not null;
}

/// <summary>
/// Cadastro, login e logout sobre o Identity (ADR 0003 e 0007). Fica na Infrastructure, e não atrás de uma
/// interface na Application, porque é autenticação de framework, não regra de negócio: a única regra (o formato
/// de nome, senha e e-mail) está no Domain, em <see cref="AccountRules"/>.
/// </summary>
public sealed class AccountService(UserManager<AppUser> users, SignInManager<AppUser> signIn, IPasswordHasher<AppUser> hasher)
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

    public async Task<RegisterResult> RegisterAsync(string? userName, string? email, string? password)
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

        await signIn.SignInAsync(user, isPersistent: false);
        return new RegisterResult(ToInfo(user), new Dictionary<string, string[]>(), IsConflict: false);
    }

    /// <summary>Login por cookie (web): confere a senha com as proteções de <see cref="CheckCredentialsAsync"/> e cria a sessão.</summary>
    public async Task<LoginResult> LoginAsync(string? userName, string? password, bool rememberMe)
    {
        var user = await CheckCredentialsAsync(userName, password);
        if (user is null)
        {
            return new LoginResult(null);
        }

        // O mesmo que o PasswordSignInAsync faz depois de conferir a senha (o app não usa dois fatores).
        await signIn.SignInWithClaimsAsync(user, rememberMe, [new Claim("amr", "pwd")]);
        return new LoginResult(ToInfo(user));
    }

    /// <summary>
    /// Confere usuário e senha sem criar sessão: serve ao login por cookie e ao token do app mobile (ADR 0010).
    /// Devolve null sem dizer o motivo (usuário inexistente, senha errada ou conta bloqueada), conta a tentativa
    /// errada para o bloqueio, recusa senha acima do máximo sem calcular hash e faz um login por vez por usuário.
    /// </summary>
    public async Task<AppUser?> CheckCredentialsAsync(string? userName, string? password)
    {
        password ??= string.Empty;

        // Senha maior que o máximo nunca foi aceita no cadastro; recusa sem calcular hash (evita negação de serviço).
        var name = AccountRules.NormalizeUserName(userName);
        if (name.Length == 0 || password.Length > AccountRules.PasswordMaxLength)
        {
            return null;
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
                return null;
            }

            var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
            return result.Succeeded ? user : null;
        }
        finally
        {
            gate.Release();
        }
    }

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

    private static AccountInfo ToInfo(AppUser user) => new(user.Id, user.UserName!, user.Email!);
}
