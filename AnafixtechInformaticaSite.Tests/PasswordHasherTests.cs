using System.Security.Cryptography;
using AnafixtechInformaticaSite.Services;

namespace AnafixtechInformaticaSite.Tests;

// Senhas usadas aqui são fictícias e existem só para exercitar o PBKDF2.
public class PasswordHasherTests
{
    [Fact]
    public void Hash_DeveUsar600MilIteracoesEConferirSenha()
    {
        var hash = PasswordHasher.Hash("senha-ficticia-123");

        Assert.StartsWith("pbkdf2-sha256$600000$", hash);
        Assert.True(PasswordHasher.EhHash(hash));
        Assert.True(PasswordHasher.Verificar("senha-ficticia-123", hash));
        Assert.False(PasswordHasher.Verificar("senha-errada-ficticia", hash));
    }

    [Fact]
    public void Verificar_DeveAceitarHashAntigoDe210MilEPedirRehash()
    {
        const int iteracoesAntigas = 210_000; // formato gravado antes desta fase
        var salt = RandomNumberGenerator.GetBytes(16);
        var esperado = Rfc2898DeriveBytes.Pbkdf2(
            password: "senha-antiga-ficticia",
            salt: salt,
            iterations: iteracoesAntigas,
            hashAlgorithm: HashAlgorithmName.SHA256,
            outputLength: 32);

        var hashAntigo =
            $"pbkdf2-sha256${iteracoesAntigas}${Convert.ToBase64String(salt)}${Convert.ToBase64String(esperado)}";

        // Usuário antigo continua entrando...
        Assert.True(PasswordHasher.Verificar("senha-antiga-ficticia", hashAntigo));

        // ...e o hash é atualizado para 600.000 no primeiro login correto.
        Assert.True(PasswordHasher.PrecisaRehash(hashAntigo));
    }

    [Fact]
    public void PrecisaRehash_NaoDeveSinalizarHashAtualNemTextoPuro()
    {
        Assert.False(PasswordHasher.PrecisaRehash(PasswordHasher.Hash("senha-ficticia-123")));
        Assert.False(PasswordHasher.PrecisaRehash("senha-em-texto-puro-ficticia"));
        Assert.False(PasswordHasher.PrecisaRehash(null));
    }
}
