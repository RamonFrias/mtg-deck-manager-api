using System.Net.Http.Json;

namespace MtgDecks.Api.Tests;

/// <summary>Atalhos de conta para os testes: a conta só entra depois de confirmar o e-mail (ADR 0013).</summary>
internal static class Contas
{
    public const string Senha = "Senha#123";

    public static Task<HttpResponseMessage> Cadastrar(HttpClient client, string nome, string? email = null, string senha = Senha, CancellationToken ct = default) =>
        client.PostAsJsonAsync("/api/auth/register", new { userName = nome, email = email ?? $"{Guid.NewGuid():N}@exemplo.com", password = senha }, ct);

    /// <summary>Confirma o e-mail com o último código que o fake recebeu; o cliente fica com a sessão.</summary>
    public static Task<HttpResponseMessage> Confirmar(MySqlFixture db, HttpClient client, string nome, CancellationToken ct = default) =>
        client.PostAsJsonAsync("/api/auth/confirm-email", new { userName = nome, code = db.Factory.Emails.LastCode(nome) }, ct);

    /// <summary>Cadastra e confirma o e-mail. O cliente sai com sessão por cookie.</summary>
    public static async Task CadastrarConfirmado(MySqlFixture db, HttpClient client, string nome, string? email = null, string senha = Senha, CancellationToken ct = default)
    {
        (await Cadastrar(client, nome, email, senha, ct)).EnsureSuccessStatusCode();
        (await Confirmar(db, client, nome, ct)).EnsureSuccessStatusCode();
    }
}
