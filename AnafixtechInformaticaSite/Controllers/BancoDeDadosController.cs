using AnafixtechInformaticaSite.Models.ViewModels;
using AnafixtechInformaticaSite.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AnafixtechInformaticaSite.Controllers
{
    // ============================================================================================
    // BancoDeDadosController — aba "Banco de dados" da dashboard.
    //
    // Permite baixar TODO o conteúdo do sistema em um único CSV (com as fotos em Base64) e
    // restaurá-lo depois. A importação MESCLA por Id: atualiza o que já existe, insere o que
    // é novo e preserva os registros que não estão no arquivo.
    //
    // Só administradores entram aqui. A importação grava em transação e valida tudo antes:
    // se algo estiver errado, nada é alterado.
    // ============================================================================================
    [Authorize(Policy = "Admin")]
    [AutoValidateAntiforgeryToken]
    public class BancoDeDadosController : Controller
    {
        // Folga acima do limite do arquivo para os campos do formulário multipart.
        private const long FolgaFormularioBytes = 4L * 1024 * 1024;

        private readonly DatabaseBackupService _backup;
        private readonly ILogger<BancoDeDadosController> _logger;

        public BancoDeDadosController(DatabaseBackupService backup, ILogger<BancoDeDadosController> logger)
        {
            _backup = backup;
            _logger = logger;
        }

        // GET /BancoDeDados
        public async Task<IActionResult> Index(CancellationToken ct)
        {
            var modelo = new BancoDeDadosViewModel
            {
                Tabelas = await _backup.ContarAsync(ct)
            };

            return View(modelo);
        }

        // GET /BancoDeDados/Exportar?incluirFotos=true
        // Gera o arquivo completo de backup. O arquivo temporário é apagado pelo sistema
        // assim que a resposta termina de ser enviada (FileOptions.DeleteOnClose).
        public async Task<IActionResult> Exportar(bool incluirFotos = true)
        {
            var caminho = Path.Combine(Path.GetTempPath(), $"anafixtech-backup-{Guid.NewGuid():N}.csv");

            var arquivo = new FileStream(caminho, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

            try
            {
                await _backup.ExportarAsync(arquivo, incluirFotos, HttpContext.RequestAborted);
                arquivo.Position = 0;

                var nome = $"anafixtech-backup-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
                return File(arquivo, "text/csv; charset=utf-8", nome);
            }
            catch
            {
                await arquivo.DisposeAsync();
                throw;
            }
        }

        // GET /BancoDeDados/ExportarTabela?tabela=ServiceOrders
        // CSV simples de uma tabela, para abrir no Excel. NÃO serve para importar.
        public async Task<IActionResult> ExportarTabela(string tabela, CancellationToken ct)
        {
            try
            {
                using var memoria = new MemoryStream();
                await _backup.ExportarTabelaCsvAsync(tabela ?? string.Empty, memoria, ct);

                var nome = $"anafixtech-{(tabela ?? "tabela").ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
                return File(memoria.ToArray(), "text/csv; charset=utf-8", nome);
            }
            catch (BackupInvalidoException ex)
            {
                TempData["Erro"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        // POST /BancoDeDados/Importar
        [HttpPost]
        [RequestSizeLimit(DatabaseBackupService.LimiteArquivoBytes + FolgaFormularioBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = DatabaseBackupService.LimiteArquivoBytes + FolgaFormularioBytes)]
        public async Task<IActionResult> Importar(IFormFile? arquivo, CancellationToken ct)
        {
            if (arquivo is null || arquivo.Length == 0)
            {
                TempData["Erro"] = "Selecione o arquivo .csv gerado pelo botão de backup.";
                return RedirectToAction(nameof(Index));
            }

            if (!string.Equals(Path.GetExtension(arquivo.FileName), ".csv", StringComparison.OrdinalIgnoreCase))
            {
                TempData["Erro"] = "O arquivo precisa ter a extensão .csv.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                await using var entrada = arquivo.OpenReadStream();
                var resultado = await _backup.ImportarAsync(entrada, ct);

                var detalhes = string.Join(" · ", resultado.Tabelas
                    .Where(t => t.Inseridos > 0 || t.Atualizados > 0)
                    .Select(t => $"{t.Tabela}: {t.Inseridos} novo(s), {t.Atualizados} atualizado(s)"));

                TempData["Ok"] =
                    $"Importação concluída: {resultado.TotalInseridos} registro(s) inserido(s), " +
                    $"{resultado.TotalAtualizados} atualizado(s) e {resultado.TotalFotos} foto(s) restaurada(s)." +
                    (string.IsNullOrEmpty(detalhes) ? string.Empty : $" {detalhes}");

                if (resultado.Avisos.Count > 0)
                    TempData["Avisos"] = string.Join("\n", resultado.Avisos);

                return RedirectToAction(nameof(Index));
            }
            catch (BackupInvalidoException ex)
            {
                // Erro de conteúdo esperado: a mensagem já explica o que corrigir.
                TempData["Erro"] = ex.Message;
                return RedirectToAction(nameof(Index));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao importar backup do banco de dados.");
                TempData["Erro"] =
                    "Não foi possível importar o backup. O arquivo pode estar corrompido ou " +
                    "incompatível com esta versão do sistema. Nenhum dado foi alterado.";
                return RedirectToAction(nameof(Index));
            }
        }
    }
}
