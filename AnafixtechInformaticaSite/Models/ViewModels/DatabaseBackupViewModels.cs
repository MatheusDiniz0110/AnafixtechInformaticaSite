using System.ComponentModel.DataAnnotations;

namespace AnafixtechInformaticaSite.Models.ViewModels
{
    // Dados da página "Banco de dados": uma linha por tabela exportável.
    public class BancoDeDadosViewModel
    {
        public List<TabelaBackupInfo> Tabelas { get; set; } = new();

        // Soma usada apenas para exibição no topo da tela.
        public int TotalRegistros => Tabelas.Sum(t => t.Registros);
    }

    public class TabelaBackupInfo
    {
        public string Nome { get; set; } = string.Empty;
        public string Rotulo { get; set; } = string.Empty;
        public int Registros { get; set; }
    }

    // Resultado da importação exibido em TempData["Ok"].
    public class ImportacaoBackupResultado
    {
        public List<ImportacaoTabelaResultado> Tabelas { get; set; } = new();
        public List<string> Avisos { get; set; } = new();
        public int TotalFotos { get; set; }

        public int TotalInseridos => Tabelas.Sum(t => t.Inseridos);
        public int TotalAtualizados => Tabelas.Sum(t => t.Atualizados);
    }

    public class ImportacaoTabelaResultado
    {
        public string Tabela { get; set; } = string.Empty;
        public int Inseridos { get; set; }
        public int Atualizados { get; set; }
    }
}
