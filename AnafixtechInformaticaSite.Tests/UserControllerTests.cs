using System.Reflection;
using AnafixtechInformaticaSite.Controllers;

namespace AnafixtechInformaticaSite.Tests;

public class UserControllerTests
{
    [Fact]
    public void NaoDeveExporActionQueRecebeSenhaPorGet()
    {
        var metodos = typeof(UserController).GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        // Antes existia Get(string email, string password), que colocava a senha na URL e
        // comparava texto puro. O teste impede que essa superfície volte sem querer.
        var actionCritica = metodos.FirstOrDefault(metodo =>
            metodo.Name == "Get" &&
            metodo.GetParameters().Length == 2 &&
            metodo.GetParameters().All(parametro => parametro.ParameterType == typeof(string)));

        Assert.Null(actionCritica);
    }
}
