using Microsoft.AspNetCore.Mvc;

namespace AnafixtechInformaticaSite.Controllers
{
    public class UserController : Controller
    {
        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public bool ChecarTokenNoHeader()
        {
            // Só informa se existe um cabeçalhoBearer. Não há consulta ao banco nem segredo na URL.
            var authHeader = Request.Headers["Authorization"].ToString();
            return !string.IsNullOrWhiteSpace(authHeader) &&
                   authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
        }

        // Action removida: /User/Get?email=...&password=... deixava a senha na URL e comparava
        // texto puro. A conferência de credenciais existe apenas em AccountController.Login.
    }
}
