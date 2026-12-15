using MtgDecks.Domain.Users;

namespace MtgDecks.Domain.Tests.Users;

public class EmailConfirmationCodeTests
{
    private static readonly DateTimeOffset s_agora = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] s_hash = [1, 2, 3];

    // ---------- geração ----------

    [Fact]
    public void Codigo_novo_tem_6_digitos()
    {
        for (var i = 0; i < 1000; i++)
        {
            var codigo = EmailConfirmationCode.NewCode();

            Assert.True(EmailConfirmationCode.IsWellFormed(codigo), $"'{codigo}' deveria ter 6 dígitos");
        }
    }

    [Fact]
    public void Codigos_novos_variam_e_usam_zeros_a_esquerda()
    {
        var codigos = Enumerable.Range(0, 5000).Select(_ => EmailConfirmationCode.NewCode()).ToList();

        // 5000 sorteios em 1 milhão: repetir muito indicaria gerador quebrado.
        Assert.True(codigos.Distinct().Count() > 4900, "os códigos deveriam variar");
        // A chance de nenhum começar com 0 em 5000 sorteios é 0,9^5000: se acontecer, o zero à esquerda sumiu.
        Assert.Contains(codigos, c => c[0] == '0');
    }

    // ---------- formato ----------

    [Theory]
    [InlineData("000000")]
    [InlineData("123456")]
    [InlineData("999999")]
    public void Seis_digitos_estao_no_formato(string codigo)
    {
        Assert.True(EmailConfirmationCode.IsWellFormed(codigo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12a456")]
    [InlineData("123 456")]
    [InlineData("١٢٣٤٥٦")] // dígitos arábicos: char.IsDigit aceitaria
    public void Fora_do_formato_e_recusado(string codigo)
    {
        Assert.False(EmailConfirmationCode.IsWellFormed(codigo));
    }

    [Fact]
    public void Normalizar_remove_os_espacos_das_pontas()
    {
        Assert.Equal("123456", EmailConfirmationCode.Normalize("  123456 "));
        Assert.Equal(string.Empty, EmailConfirmationCode.Normalize(null));
    }

    // ---------- validade, tentativas e reenvio ----------

    [Fact]
    public void Codigo_emitido_vale_por_15_minutos_sem_tentativas()
    {
        var codigo = EmailConfirmationCode.Issue(Guid.NewGuid(), s_hash, s_agora);

        Assert.Equal(s_agora, codigo.SentAt);
        Assert.Equal(s_agora.AddMinutes(15), codigo.ExpiresAt);
        Assert.Equal(0, codigo.Attempts);
        Assert.True(codigo.CanBeChecked(s_agora));
    }

    [Fact]
    public void Expira_exatamente_aos_15_minutos()
    {
        var codigo = EmailConfirmationCode.Issue(Guid.NewGuid(), s_hash, s_agora);

        Assert.False(codigo.IsExpired(s_agora.AddMinutes(15).AddTicks(-1)));
        Assert.True(codigo.IsExpired(s_agora.AddMinutes(15)));
        Assert.False(codigo.CanBeChecked(s_agora.AddMinutes(15)));
    }

    [Fact]
    public void Reenvio_so_depois_de_60_segundos()
    {
        var codigo = EmailConfirmationCode.Issue(Guid.NewGuid(), s_hash, s_agora);

        Assert.False(codigo.CanResend(s_agora));
        Assert.False(codigo.CanResend(s_agora.AddSeconds(59)));
        Assert.True(codigo.CanResend(s_agora.AddSeconds(60)));
    }

    [Fact]
    public void Codigo_sem_hash_e_recusado()
    {
        Assert.Throws<ArgumentException>(() => EmailConfirmationCode.Issue(Guid.NewGuid(), [], s_agora));
    }

    [Fact]
    public void Limites_decididos()
    {
        Assert.Equal(6, EmailConfirmationCode.CodeLength);
        Assert.Equal(5, EmailConfirmationCode.MaxAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), EmailConfirmationCode.Lifetime);
        Assert.Equal(TimeSpan.FromSeconds(60), EmailConfirmationCode.ResendInterval);
    }
}
