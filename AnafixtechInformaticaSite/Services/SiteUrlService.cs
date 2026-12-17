// =============================================================================================
// SiteUrlService — endereço público canônico do site.
//
// canonical, Open Graph e sitemap precisam de UMA URL estável. Usar Request.Host deixava
// que qualquer pessoa inventasse um Host no cabeçalho e poluísse esses links.
//
// Regra adotada:
//   - produção: obrigatório configurar Site:BaseUrl (variável Site__BaseUrl no Render);
//   - desenvolvimento: se não houver configuração, usa o Host local só para facilitar testes.
// =============================================================================================

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace AnafixtechInformaticaSite.Services
{
    public sealed class SiteUrlService
    {
        private readonly IConfiguration _configuration;
        private readonly IHttpContextAccessor _http;
        private readonly bool _producao;

        public SiteUrlService(
            IConfiguration configuration,
            IHttpContextAccessor http,
            IWebHostEnvironment ambiente)
        {
            _configuration = configuration;
            _http = http;
            _producao = !ambiente.IsDevelopment();
        }

        // Base sem barra final, por exemplo: https://exemplo.onrender.com
        public string BaseUrl
        {
            get
            {
                var configurado = _configuration["Site:BaseUrl"] ?? _configuration["SiteUrl"];

                if (!string.IsNullOrWhiteSpace(configurado))
                {
                    ValidarBaseUrl(configurado);
                    return configurado!.Trim().TrimEnd('/');
                }

                if (_producao)
                {
                    throw new InvalidOperationException(
                        "Site:BaseUrl não configurado. Defina Site__BaseUrl com o endereço público " +
                        "do site (sem barra final) e faça um novo deploy.");
                }

                var request = _http.HttpContext?.Request;
                return request is null
                    ? "http://localhost"
                    : $"{request.Scheme}://{request.Host}";
            }
        }

        // Monta uma URL absoluta a partir de um caminho do site.
        public string Url(string caminho)
        {
            var relativo = "/" + (caminho ?? string.Empty).TrimStart('/');
            return BaseUrl + relativo;
        }

        // Chamado também na subida (Program.cs) para falhar antes de abrir a porta.
        public static void ValidarBaseUrl(string? valor)
        {
            var texto = valor?.Trim();

            if (string.IsNullOrWhiteSpace(texto) ||
                !Uri.TryCreate(texto, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new InvalidOperationException(
                    "Site:BaseUrl inválido. Use uma URL absoluta http:// ou https:// " +
                    "(variável de ambiente Site__BaseUrl). Nenhum valor é exibido no log.");
            }
        }
    }
}
