using AnafixtechInformaticaSite.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace AnafixtechInformaticaSite.Tests;

// Domínios terminados em .example.test não existem na internet: são só fictícios.
public class SiteUrlServiceTests
{
    [Fact]
    public void BaseUrl_DeveVirDaConfiguracaoESemBarraFinal()
    {
        var servico = CriarServico(
            ambiente: "Production",
            chave: "Site:BaseUrl",
            valor: "https://site-ficticio.example.test/");

        Assert.Equal("https://site-ficticio.example.test", servico.BaseUrl);
        Assert.Equal(
            "https://site-ficticio.example.test/Home/Privacy",
            servico.Url("/Home/Privacy"));
    }

    [Fact]
    public void BaseUrl_EmDesenvolvimento_DeveUsarHostLocalQuandoNaoHaConfiguracao()
    {
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        http.HttpContext!.Request.Scheme = "http";
        http.HttpContext.Request.Host = new HostString("localhost:5199");

        var servico = new SiteUrlService(
            new ConfigurationBuilder().Build(),
            http,
            Ambiente("Development"));

        Assert.Equal("http://localhost:5199", servico.BaseUrl);
    }

    [Fact]
    public void ValidarBaseUrl_DeveRecusarValorQueNaoEUrlAbsoluta()
    {
        Assert.Throws<InvalidOperationException>(() => SiteUrlService.ValidarBaseUrl("host-falso"));
        Assert.Throws<InvalidOperationException>(() => SiteUrlService.ValidarBaseUrl("ftp://exemplo.example.test"));
    }

    private static SiteUrlService CriarServico(string ambiente, string chave, string valor)
    {
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [chave] = valor })
            .Build();

        return new SiteUrlService(configuracao, new HttpContextAccessor(), Ambiente(ambiente));
    }

    private static IWebHostEnvironment Ambiente(string nome) => new AmbienteFicticio { EnvironmentName = nome };

    private sealed class AmbienteFicticio : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testes";
        public string ApplicationName { get; set; } = "Testes";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
