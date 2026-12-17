// =============================================================================================
// SeoController — serve o /sitemap.xml, que lista as páginas que devem ser indexadas.
//
// O sitemap é gerado pelo próprio site, mas a base das URLs vem de Site:BaseUrl (configuração),
// e não do cabeçalho Host da requisição. Isso evita que um Host falso polua os links indexados.
//
// O /robots.txt agora é um arquivo estático em wwwroot/robots.txt, servido pelo
// app.UseStaticFiles() antes do routing; não deve haver action que capture essa rota.
// =============================================================================================

using AnafixtechInformaticaSite.Services;
using Microsoft.AspNetCore.Mvc;
using System.Xml.Linq;

namespace AnafixtechInformaticaSite.Controllers
{
    public class SeoController : Controller
    {
        private readonly SiteUrlService _siteUrl;

        public SeoController(SiteUrlService siteUrl)
        {
            _siteUrl = siteUrl;
        }

        // -----------------------------------------------------------------------------------------
        // /sitemap.xml
        // -----------------------------------------------------------------------------------------
        [HttpGet]
        [Route("/sitemap.xml")]
        [ResponseCache(Duration = 3600)]
        public IActionResult Sitemap()
        {
            // Páginas públicas do site, na ordem de importância.
            var caminhos = new[]
            {
                "/",                       // home
                "/Services",               // catálogo de serviços
                "/ServiceRequest/Create",  // formulário de solicitação
                "/Home/Sobre",             // sobre a empresa
                "/Home/Forum",             // dúvidas frequentes
                "/ServiceRequest/Acompanhar", // consulta de protocolo
                "/Home/Privacy",           // política de privacidade
                "/Home/Terms",             // termos de uso
                "/Home/Refund"             // cancelamento, trocas e reembolso
            };

            XNamespace ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

            var documento = new XDocument(
                new XElement(ns + "urlset",
                    caminhos.Select(caminho =>
                        new XElement(ns + "url",
                            new XElement(ns + "loc", _siteUrl.Url(caminho))
                        )
                    )
                )
            );

            // Declaração XML no topo, como os buscadores esperam.
            var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + documento.ToString();

            return Content(xml, "application/xml; charset=utf-8");
        }
    }
}
