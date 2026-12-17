using AnafixtechInformaticaSite.Controllers;
using AnafixtechInformaticaSite.Models;
using AnafixtechInformaticaSite.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace AnafixtechInformaticaSite.Tests;

public class AccountControllerTests
{
    [Fact]
    public async Task Register_DeveUsarMesmaMensagemParaEmailOuUsuarioDuplicado()
    {
        var mensagemEmail = await MensagemAoDuplicarEmail();
        var mensagemUsuario = await MensagemAoDuplicarUsuario();

        // Se as mensagens fossem diferentes, o formulário viraria uma consulta de cadastro:
        // bastaria tentar um e-mail para saber se aquela pessoa tem conta no site.
        Assert.Equal(mensagemEmail, mensagemUsuario);
        Assert.DoesNotContain("cadastrado", mensagemEmail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("em uso", mensagemEmail, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> MensagemAoDuplicarEmail()
    {
        using var banco = TestHelpers.NovoBanco();
        AdicionarUsuarioExistente(banco);
        var controller = NovoController(banco);

        var modelo = NovoModelo();
        modelo.Email = "existente@example.test";

        await controller.Register(modelo);
        return controller.ModelState[string.Empty]!.Errors[0].ErrorMessage!;
    }

    private static async Task<string> MensagemAoDuplicarUsuario()
    {
        using var banco = TestHelpers.NovoBanco();
        AdicionarUsuarioExistente(banco);
        var controller = NovoController(banco);

        var modelo = NovoModelo();
        modelo.Username = "usuario-existente";

        await controller.Register(modelo);
        return controller.ModelState[string.Empty]!.Errors[0].ErrorMessage!;
    }

    private static void AdicionarUsuarioExistente(Data.AppDbContext banco)
    {
        banco.Users.Add(new User
        {
            Username = "usuario-existente",
            Name = "Nome Ficticio",
            Email = "existente@example.test",
            Password = PasswordHasher.Hash("senha-ficticia-123"),
            isAdmin = false,
            isActive = true
        });
        banco.SaveChanges();
    }

    private static RegisterViewModel NovoModelo() => new()
    {
        Username = "usuario-novo",
        Name = "Nome Novo Ficticio",
        Email = "novo@example.test",
        Password = "senha-ficticia-456"
    };

    private static AccountController NovoController(Data.AppDbContext banco) => new(
        banco,
        new ConfigurationBuilder().Build())
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
    };
}
