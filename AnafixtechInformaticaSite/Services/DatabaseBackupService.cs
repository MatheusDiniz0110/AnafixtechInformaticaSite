using AnafixtechInformaticaSite.Data;
using AnafixtechInformaticaSite.Models;
using AnafixtechInformaticaSite.Models.ViewModels;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace AnafixtechInformaticaSite.Services
{
    // Erro de conteúdo do backup. A mensagem é exibida ao administrador, por isso
    // ela sempre diz a seção/linha/coluna que precisa ser corrigida.
    public class BackupInvalidoException : Exception
    {
        public BackupInvalidoException(string mensagem) : base(mensagem)
        {
        }
    }

    // Exporta e importa todo o conteúdo do banco em um único arquivo CSV.
    //
    // O arquivo tem seções (uma por tabela), porque um CSV tradicional aceita apenas
    // um cabeçalho. Os marcadores começam com "#ANAFIXTECH:" e são linhas de um campo
    // só; as linhas de dados sempre têm mais de um campo, então não há ambiguidade.
    //
    // A importação é uma MESCLAGEM por Id:
    //   - Id existente  -> atualiza os campos;
    //   - Id novo       -> insere preservando o Id;
    //   - registro que existe no destino e não está no arquivo -> permanece intacto.
    public class DatabaseBackupService
    {
        public const int FormatoVersao = 1;

        // Limite do arquivo recebido pela importação (o mesmo limite usado no controller).
        public const long LimiteArquivoBytes = 512L * 1024 * 1024;

        // Mesmo limite já usado no upload de fotos do formulário público.
        public const long LimiteFotoBytes = 5L * 1024 * 1024;

        private const string Prefixo = "#ANAFIXTECH:";

        private static readonly HashSet<string> TiposFotoPermitidos = new(StringComparer.OrdinalIgnoreCase)
        {
            "image/jpeg", "image/png", "image/webp"
        };

        // A ordem importa: os pais vêm antes dos filhos para respeitar as chaves estrangeiras.
        private static readonly TabelaBackup[] Tabelas =
        {
            new(typeof(User), "Users", "Usuários"),
            new(typeof(Service), "Services", "Serviços"),
            new(typeof(HomePageInformation), "HomePageInformation", "Dados da página inicial"),
            new(typeof(StockItem), "StockItems", "Estoque"),
            new(typeof(ServiceOrder), "ServiceOrders", "Ordens de serviço"),
            new(typeof(StatusHistoryEntry), "StatusHistory", "Histórico das OS"),
            new(typeof(FinancialEntry), "FinancialEntries", "Lançamentos financeiros"),
            new(typeof(FinancialSuggestion), "FinancialSuggestions", "Sugestões financeiras"),
            new(typeof(Agendamento), "Agendamentos", "Agenda"),
            new(typeof(HorarioDisponivel), "HorariosDisponiveis", "Horários disponíveis"),
            new(typeof(SupportTicket), "SupportTickets", "Tickets"),
            new(typeof(Notification), "Notifications", "Notificações"),
            new(typeof(CompanyAccount), "CompanyAccounts", "Contas da empresa"),
            new(typeof(ServiceRequest), "ServiceRequests", "Solicitações")
        };

        // Chaves estrangeiras conferidas antes de tocar no banco. Se o pai não existe
        // nem no destino nem no próprio arquivo, a importação é recusada com uma mensagem clara.
        private static readonly (string Tabela, string Propriedade, string Destino, bool Obrigatoria)[] ChavesEstrangeiras =
        {
            ("ServiceOrders", "ServiceId", "Services", false),
            ("ServiceOrders", "StockItemId", "StockItems", false),
            ("StatusHistory", "ServiceOrderId", "ServiceOrders", true),
            ("FinancialEntries", "ServiceOrderId", "ServiceOrders", false),
            ("FinancialEntries", "StockItemId", "StockItems", false),
            ("FinancialSuggestions", "ServiceOrderId", "ServiceOrders", true),
            ("FinancialSuggestions", "FinancialEntryId", "FinancialEntries", false),
            ("Agendamentos", "ServiceOrderId", "ServiceOrders", false),
            ("HorariosDisponiveis", "AgendamentoId", "Agendamentos", false),
            ("ServiceRequests", "UserId", "Users", false),
            ("ServiceRequests", "ServiceId", "Services", false),
            ("ServiceRequests", "ServiceOrderId", "ServiceOrders", false)
        };

        private readonly AppDbContext _context;
        private readonly ILogger<DatabaseBackupService> _logger;
        private readonly AccountSecretProtector _protetor;

        public DatabaseBackupService(AppDbContext context, ILogger<DatabaseBackupService> logger,
            AccountSecretProtector protetor)
        {
            _context = context;
            _logger = logger;
            _protetor = protetor;
        }

        // =====================================================================================
        // CONTAGENS PARA A TELA
        // =====================================================================================
        public async Task<List<TabelaBackupInfo>> ContarAsync(CancellationToken ct = default)
        {
            var lista = new List<TabelaBackupInfo>();

            foreach (var tabela in Tabelas)
            {
                lista.Add(new TabelaBackupInfo
                {
                    Nome = tabela.Nome,
                    Rotulo = tabela.Rotulo,
                    Registros = await ContarGenericoAsync(tabela.Tipo, ct)
                });
            }

            return lista;
        }

        // =====================================================================================
        // EXPORTAÇÃO
        // =====================================================================================
        public async Task ExportarAsync(Stream destino, bool incluirFotos, CancellationToken ct = default)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var comHash = new HashingWriteStream(destino, hash, leaveOpen: true);

            using (var writer = new StreamWriter(comHash, new UTF8Encoding(true), 64 * 1024, leaveOpen: true))
            using (var csv = new CsvWriter(writer, ConfiguracaoEscrita()))
            {
                EscreverMarcador(csv, $"{Prefixo}FORMAT:{FormatoVersao}");
                EscreverMarcador(csv, $"{Prefixo}EXPORTED:{DateTimeOffset.UtcNow:O}");
                EscreverMarcador(csv, $"{Prefixo}PHOTOS:{(incluirFotos ? "true" : "false")}");

                var resumo = new List<(string Tabela, int Linhas)>();

                foreach (var tabela in Tabelas)
                {
                    ct.ThrowIfCancellationRequested();

                    var colunas = ObterColunas(tabela.Tipo);
                    var registros = await ListarAsync(tabela.Tipo, ct);

                    EscreverMarcador(csv, $"{Prefixo}TABLE:{tabela.Nome}");

                    foreach (var coluna in colunas)
                        csv.WriteField(coluna.Name);
                    csv.NextRecord();

                    foreach (var registro in registros)
                    {
                        foreach (var coluna in colunas)
                            csv.WriteField(Formatar(coluna.GetValue(registro)));
                        csv.NextRecord();
                    }

                    resumo.Add((tabela.Nome, registros.Count));
                }

                if (incluirFotos)
                {
                    EscreverMarcador(csv, $"{Prefixo}PHOTOS");
                    csv.WriteField("ServiceRequestId");
                    csv.WriteField("ContentType");
                    csv.WriteField("Base64");
                    csv.NextRecord();

                    var fotos = _context.ServiceRequests.AsNoTracking()
                        .Where(r => r.PhotoData != null && r.PhotoData.Length > 0)
                        .OrderBy(r => r.Id)
                        .Select(r => new { r.Id, r.PhotoContentType, r.PhotoData })
                        .AsAsyncEnumerable();

                    await foreach (var foto in fotos.WithCancellation(ct))
                    {
                        csv.WriteField(foto.Id.ToString(CultureInfo.InvariantCulture));
                        csv.WriteField(foto.PhotoContentType ?? "application/octet-stream");
                        csv.WriteField(Convert.ToBase64String(foto.PhotoData!));
                        csv.NextRecord();
                    }
                }

                EscreverMarcador(csv, $"{Prefixo}SUMMARY");
                csv.WriteField("Table");
                csv.WriteField("Rows");
                csv.NextRecord();

                foreach (var item in resumo)
                {
                    csv.WriteField(item.Tabela);
                    csv.WriteField(item.Linhas.ToString(CultureInfo.InvariantCulture));
                    csv.NextRecord();
                }

                csv.Flush();
                writer.Flush();
            }

            // O checksum cobre todos os bytes anteriores à própria linha do checksum.
            var checksum = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            var rodape = $"{Prefixo}CHECKSUM:{checksum}\r\n{Prefixo}END\r\n";
            var bytes = Encoding.UTF8.GetBytes(rodape);

            await destino.WriteAsync(bytes, ct);
            await destino.FlushAsync(ct);

            _logger.LogInformation("Backup exportado ({Fotos}).", incluirFotos ? "com fotos" : "sem fotos");
        }

        // Exporta uma única tabela em CSV comum (um cabeçalho e as linhas), útil para
        // conferência no Excel. Esse arquivo NÃO serve para importar; a importação usa o
        // arquivo completo gerado por ExportarAsync.
        public async Task ExportarTabelaCsvAsync(string nomeTabela, Stream destino, CancellationToken ct = default)
        {
            var tabela = Tabelas.FirstOrDefault(t =>
                string.Equals(t.Nome, nomeTabela, StringComparison.OrdinalIgnoreCase));

            if (tabela is null)
                throw new BackupInvalidoException($"Tabela desconhecida: {nomeTabela}.");

            var colunas = ObterColunas(tabela.Tipo);
            var registros = await ListarAsync(tabela.Tipo, ct);

            using var writer = new StreamWriter(destino, new UTF8Encoding(true), 64 * 1024, leaveOpen: true);
            using var csv = new CsvWriter(writer, ConfiguracaoEscrita());

            foreach (var coluna in colunas)
                csv.WriteField(coluna.Name);
            csv.NextRecord();

            foreach (var registro in registros)
            {
                foreach (var coluna in colunas)
                    csv.WriteField(Formatar(coluna.GetValue(registro)));
                csv.NextRecord();
            }

            csv.Flush();
            await writer.FlushAsync(ct);
        }

        // =====================================================================================
        // IMPORTAÇÃO
        // =====================================================================================
        public async Task<ImportacaoBackupResultado> ImportarAsync(Stream entrada, CancellationToken ct = default)
        {
            var caminho = Path.Combine(Path.GetTempPath(), $"anafixtech-import-{Guid.NewGuid():N}.csv");

            try
            {
                await CopiarComLimiteAsync(entrada, caminho, ct);

                ValidarChecksum(caminho);

                var plano = await ValidarAsync(caminho, ct);
                var resultado = await AplicarAsync(caminho, plano, ct);

                _logger.LogInformation(
                    "Backup importado: {Inseridos} inseridos, {Atualizados} atualizados, {Fotos} fotos.",
                    resultado.TotalInseridos, resultado.TotalAtualizados, resultado.TotalFotos);

                return resultado;
            }
            finally
            {
                try
                {
                    if (File.Exists(caminho)) File.Delete(caminho);
                }
                catch
                {
                    // Arquivo temporário: se o Windows ainda estiver com o handle aberto,
                    // a limpeza pode ser tentada pelo sistema depois. Não esconde o erro real.
                }
            }
        }

        private static async Task CopiarComLimiteAsync(Stream entrada, string caminho, CancellationToken ct)
        {
            await using var destino = new FileStream(caminho, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous);

            var buffer = new byte[64 * 1024];
            long total = 0;

            int lidos;
            while ((lidos = await entrada.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                total += lidos;

                if (total > LimiteArquivoBytes)
                    throw new BackupInvalidoException(
                        $"O arquivo passa do limite de {LimiteArquivoBytes / (1024 * 1024)} MB. " +
                        "Gere um backup sem as fotos para reduzir o tamanho.");

                await destino.WriteAsync(buffer.AsMemory(0, lidos), ct);
            }

            if (total == 0)
                throw new BackupInvalidoException("O arquivo enviado está vazio.");
        }

        // =====================================================================================
        // VALIDAÇÃO DO CONTEÚDO (não grava nada)
        // =====================================================================================
        private async Task<PlanoImportacao> ValidarAsync(string caminho, CancellationToken ct)
        {
            var plano = new PlanoImportacao();
            var destino = await CarregarChavesDestinoAsync(ct);
            var chavesArquivo = Tabelas.ToDictionary(t => t.Nome, _ => new HashSet<int>(), StringComparer.Ordinal);
            var contagens = new Dictionary<string, int>(StringComparer.Ordinal);
            var resumo = new Dictionary<string, int>(StringComparer.Ordinal);
            var usuariosDestinoBruto = await _context.Users.AsNoTracking()
                .Select(u => new { u.Id, u.isAdmin, u.isActive, u.Password })
                .ToDictionaryAsync(u => u.Id, ct);
            var usuariosDestino = usuariosDestinoBruto.ToDictionary(
                item => item.Key,
                item => new UsuarioArquivo(item.Value.isAdmin, item.Value.isActive, item.Value.Password),
                EqualityComparer<int>.Default);
            var usuariosArquivo = new Dictionary<int, UsuarioArquivo>();

            string? secao = null;
            IReadOnlyList<PropertyInfo>? colunas = null;
            Dictionary<string, int>? mapa = null;
            string[]? cabecalho = null;
            var secoesVistas = new HashSet<string>(StringComparer.Ordinal);

            await using (var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await PercorrerAsync(arquivo, async evento =>
                {
                    switch (evento.Tipo)
                    {
                        case TipoEventoBackup.Metadado:
                            if (evento.Nome == "PHOTOS")
                                plano.IncluiFotos = string.Equals(evento.Campos[0], "true", StringComparison.OrdinalIgnoreCase);
                            break;

                        case TipoEventoBackup.InicioTabela:
                            secao = evento.Nome;
                            secoesVistas.Add(secao);
                            colunas = ObterColunas(Tabelas.First(t => t.Nome == secao).Tipo);
                            cabecalho = null;
                            mapa = null;
                            contagens[secao] = 0;
                            break;

                        case TipoEventoBackup.InicioFotos:
                            secao = "PHOTOS";
                            secoesVistas.Add(secao);
                            colunas = null;
                            cabecalho = null;
                            mapa = null;
                            break;

                        case TipoEventoBackup.InicioResumo:
                            secao = "SUMMARY";
                            colunas = null;
                            cabecalho = null;
                            mapa = null;
                            break;

                        case TipoEventoBackup.Cabecalho:
                            cabecalho = evento.Campos;
                            mapa = ValidarCabecalho(evento.Nome, evento.Campos, colunas);
                            break;

                        case TipoEventoBackup.Linha:
                            if (secao == "PHOTOS")
                            {
                                ValidarFoto(evento, mapa, chavesArquivo, destino, plano);
                                break;
                            }

                            if (secao == "SUMMARY")
                            {
                                ValidarResumo(evento, mapa, resumo);
                                break;
                            }

                            if (secao is null || colunas is null || mapa is null)
                                throw new BackupInvalidoException($"Seção inválida na linha {evento.Linha}.");

                            ValidarLinhaTabela(evento, secao, colunas, mapa, chavesArquivo, destino,
                                usuariosDestino, usuariosArquivo);

                            contagens[secao] = contagens.GetValueOrDefault(secao) + 1;
                            break;
                    }

                    await Task.CompletedTask;
                }, ct);
            }

            if (contagens.Count == 0)
                throw new BackupInvalidoException("O backup não contém nenhuma tabela.");

            // O resumo do rodapé precisa bater com o que foi realmente lido.
            foreach (var item in contagens)
            {
                if (!resumo.TryGetValue(item.Key, out var linhasResumo))
                    throw new BackupInvalidoException($"O resumo não informa a tabela {item.Key}.");

                if (linhasResumo != item.Value)
                    throw new BackupInvalidoException(
                        $"A tabela {item.Key} tem {item.Value} linha(s), mas o resumo informa {linhasResumo}.");
            }

            foreach (var item in resumo)
            {
                if (!contagens.ContainsKey(item.Key))
                    throw new BackupInvalidoException($"O resumo cita a tabela {item.Key}, que não está no arquivo.");
            }

            if (plano.IncluiFotos && !secoesVistas.Contains("PHOTOS"))
                throw new BackupInvalidoException("O arquivo informa que contém fotos, mas a seção de fotos não existe.");

            if (!plano.IncluiFotos && secoesVistas.Contains("PHOTOS"))
                throw new BackupInvalidoException("O arquivo informa que não contém fotos, mas a seção de fotos existe.");

            ValidarAdministrador(usuariosDestino, usuariosArquivo);

            plano.Contagens = contagens;
            return plano;
        }

        private void ValidarLinhaTabela(EventoBackup evento, string tabela, IReadOnlyList<PropertyInfo> colunas,
            Dictionary<string, int> mapa, Dictionary<string, HashSet<int>> chavesArquivo,
            Dictionary<string, HashSet<int>> destino, Dictionary<int, UsuarioArquivo> usuariosDestino,
            Dictionary<int, UsuarioArquivo> usuariosArquivo)
        {
            var contexto = $"{tabela}.csv, linha {evento.Linha}";

            var id = LerInteiro(evento.Campos, mapa["Id"], contexto, "Id");
            if (id <= 0)
                throw new BackupInvalidoException($"{contexto}: o Id precisa ser maior que zero.");

            if (!chavesArquivo[tabela].Add(id))
                throw new BackupInvalidoException($"{contexto}: o Id {id} aparece mais de uma vez.");

            string? senha = null;

            foreach (var coluna in colunas)
            {
                if (coluna.Name == "Id") continue;

                var indice = mapa[coluna.Name];
                var valor = evento.Campos[indice];

                if (tabela == "Users" && coluna.Name == "Password")
                {
                    senha = string.IsNullOrWhiteSpace(valor) ? null : valor;

                    if (senha is not null && !PasswordHasher.EhHash(senha))
                        throw new BackupInvalidoException(
                            $"{contexto}, coluna Password: o valor precisa ser um hash PBKDF2 gerado pelo sistema.");

                    continue;
                }

                // A conversão também valida obrigatoriedade, enums, datas e decimais.
                ConverterValor(coluna, valor, $"{contexto}, coluna {coluna.Name}");
            }

            foreach (var fk in ChavesEstrangeiras.Where(f => f.Tabela == tabela))
            {
                var indice = mapa[fk.Propriedade];
                var valor = evento.Campos[indice];

                if (string.IsNullOrWhiteSpace(valor))
                {
                    if (fk.Obrigatoria)
                        throw new BackupInvalidoException(
                            $"{contexto}, coluna {fk.Propriedade}: o valor é obrigatório.");
                    continue;
                }

                var idRelacionado = LerInteiro(evento.Campos, indice, contexto, fk.Propriedade);

                if (!ExisteChave(destino, chavesArquivo, fk.Destino, idRelacionado))
                    throw new BackupInvalidoException(
                        $"{contexto}, coluna {fk.Propriedade}: não existe {fk.Destino} com Id {idRelacionado}.");
            }

            if (tabela == "Users")
            {
                var admin = LerBooleano(evento.Campos, mapa["isAdmin"], contexto, "isAdmin");
                var ativo = LerBooleano(evento.Campos, mapa["isActive"], contexto, "isActive");

                if (senha is null && !usuariosDestino.ContainsKey(id))
                    throw new BackupInvalidoException($"{contexto}: um usuário novo precisa de senha.");

                usuariosArquivo[id] = new UsuarioArquivo(admin, ativo, senha);
            }
        }

        private void ValidarFoto(EventoBackup evento, Dictionary<string, int>? mapa,
            Dictionary<string, HashSet<int>> chavesArquivo, Dictionary<string, HashSet<int>> destino,
            PlanoImportacao plano)
        {
            if (mapa is null)
                throw new BackupInvalidoException($"Seção de fotos sem cabeçalho (linha {evento.Linha}).");

            var contexto = $"Fotos, linha {evento.Linha}";
            var servicoId = LerInteiro(evento.Campos, mapa["ServiceRequestId"], contexto, "ServiceRequestId");
            var contentType = evento.Campos[mapa["ContentType"]];
            var base64 = evento.Campos[mapa["Base64"]];

            if (!ExisteChave(destino, chavesArquivo, "ServiceRequests", servicoId))
                throw new BackupInvalidoException(
                    $"{contexto}: não existe ServiceRequests com Id {servicoId}.");

            if (!TiposFotoPermitidos.Contains(contentType))
                throw new BackupInvalidoException(
                    $"{contexto}: tipo de foto não permitido ({contentType}). Use image/jpeg, image/png ou image/webp.");

            if (string.IsNullOrWhiteSpace(base64))
                throw new BackupInvalidoException($"{contexto}: o Base64 da foto está vazio.");

            if (!plano.Fotos.Add(servicoId))
                throw new BackupInvalidoException($"{contexto}: a solicitação {servicoId} aparece mais de uma vez.");

            try
            {
                var bytes = Convert.FromBase64String(base64);

                if (bytes.Length == 0 || bytes.Length > LimiteFotoBytes)
                    throw new BackupInvalidoException(
                        $"{contexto}: a foto precisa ter entre 1 byte e {LimiteFotoBytes / (1024 * 1024)} MB.");

                plano.TotalFotos++;
            }
            catch (FormatException)
            {
                throw new BackupInvalidoException($"{contexto}: o Base64 da foto é inválido.");
            }
        }

        private static void ValidarResumo(EventoBackup evento, Dictionary<string, int>? mapa,
            Dictionary<string, int> resumo)
        {
            if (mapa is null)
                throw new BackupInvalidoException($"Seção de resumo sem cabeçalho (linha {evento.Linha}).");

            var contexto = $"Resumo, linha {evento.Linha}";
            var tabela = evento.Campos[mapa["Table"]];
            var linhas = LerInteiro(evento.Campos, mapa["Rows"], contexto, "Rows");

            if (linhas < 0)
                throw new BackupInvalidoException($"{contexto}: a contagem não pode ser negativa.");

            if (!resumo.TryAdd(tabela, linhas))
                throw new BackupInvalidoException($"{contexto}: a tabela {tabela} aparece mais de uma vez no resumo.");

            if (!Tabelas.Any(t => t.Nome == tabela))
                throw new BackupInvalidoException($"{contexto}: tabela desconhecida ({tabela}).");
        }

        private static void ValidarAdministrador(
            Dictionary<int, UsuarioArquivo> usuariosDestino,
            Dictionary<int, UsuarioArquivo> usuariosArquivo)
        {
            var efetivos = usuariosDestino.ToDictionary(
                item => item.Key,
                item => new UsuarioEfetivo(item.Value.Admin, item.Value.Ativo, item.Value.Senha ?? string.Empty));

            foreach (var item in usuariosArquivo)
            {
                if (efetivos.TryGetValue(item.Key, out var atual))
                {
                    efetivos[item.Key] = new UsuarioEfetivo(
                        item.Value.Admin,
                        item.Value.Ativo,
                        item.Value.Senha ?? atual.Senha);
                }
                else
                {
                    efetivos[item.Key] = new UsuarioEfetivo(
                        item.Value.Admin,
                        item.Value.Ativo,
                        item.Value.Senha ?? string.Empty);
                }
            }

            var temAdmin = efetivos.Values.Any(u =>
                u.Admin && u.Ativo && PasswordHasher.EhHash(u.Senha));

            if (!temAdmin)
                throw new BackupInvalidoException(
                    "A importação deixaria o sistema sem administrador ativo com senha válida. " +
                    "Inclua um usuário admin ativo no backup.");
        }

        // =====================================================================================
        // APLICAÇÃO DA MESCLAGEM (dentro de uma transação quando o banco é relacional)
        // =====================================================================================
        private async Task<ImportacaoBackupResultado> AplicarAsync(string caminho, PlanoImportacao plano,
            CancellationToken ct)
        {
            var resultado = new ImportacaoBackupResultado { TotalFotos = plano.TotalFotos };

            IDbContextTransaction? transacao = null;
            if (_context.Database.IsRelational())
                transacao = await _context.Database.BeginTransactionAsync(ct);

            try
            {
                string? secao = null;
                IReadOnlyList<PropertyInfo>? colunas = null;
                Dictionary<string, int>? mapa = null;
                Dictionary<int, object>? existentes = null;
                ImportacaoTabelaResultado? resultadoTabela = null;
                var alterou = false;

                async Task FinalizarSecaoAsync()
                {
                    if (!alterou) return;

                    await _context.SaveChangesAsync(ct);
                    alterou = false;
                }

                await using (var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await PercorrerAsync(arquivo, async evento =>
                    {
                        switch (evento.Tipo)
                        {
                            case TipoEventoBackup.InicioTabela:
                                await FinalizarSecaoAsync();

                                secao = evento.Nome;
                                var tipo = Tabelas.First(t => t.Nome == secao).Tipo;
                                colunas = ObterColunas(tipo);
                                mapa = null;
                                existentes = await CarregarExistentesAsync(tipo, ct);
                                resultadoTabela = new ImportacaoTabelaResultado { Tabela = secao };
                                resultado.Tabelas.Add(resultadoTabela);
                                break;

                            case TipoEventoBackup.InicioFotos:
                                await FinalizarSecaoAsync();
                                secao = "PHOTOS";
                                colunas = null;
                                mapa = null;
                                existentes = null;
                                break;

                            case TipoEventoBackup.InicioResumo:
                                await FinalizarSecaoAsync();
                                secao = "SUMMARY";
                                colunas = null;
                                mapa = null;
                                existentes = null;
                                break;

                            case TipoEventoBackup.Fim:
                                await FinalizarSecaoAsync();
                                break;

                            case TipoEventoBackup.Cabecalho:
                                mapa = ValidarCabecalho(evento.Nome, evento.Campos, colunas);
                                break;

                            case TipoEventoBackup.Linha:
                                if (secao == "PHOTOS")
                                {
                                    await AplicarFotoAsync(evento, mapa, ct);
                                    break;
                                }

                                if (secao == "SUMMARY") break;

                                if (secao is null || colunas is null || mapa is null || existentes is null || resultadoTabela is null)
                                    throw new BackupInvalidoException($"Seção inválida na linha {evento.Linha}.");

                                AplicarLinhaTabela(evento, secao, colunas, mapa, existentes, resultadoTabela);
                                alterou = true;
                                break;
                        }
                    }, ct);
                }

                await FinalizarSecaoAsync();

                await VerificarAdministradorNoBancoAsync(ct);
                await AdicionarAvisoCriptografiaAsync(resultado, ct);

                if (_context.Database.IsNpgsql())
                    await ResetarSequenciasAsync(ct);

                if (transacao is not null)
                    await transacao.CommitAsync(ct);

                return resultado;
            }
            catch
            {
                if (transacao is not null)
                    await transacao.RollbackAsync(ct);
                throw;
            }
            finally
            {
                if (transacao is not null)
                    await transacao.DisposeAsync();
            }
        }

        private void AplicarLinhaTabela(EventoBackup evento, string tabela, IReadOnlyList<PropertyInfo> colunas,
            Dictionary<string, int> mapa, Dictionary<int, object> existentes,
            ImportacaoTabelaResultado resultado)
        {
            var contexto = $"{tabela}.csv, linha {evento.Linha}";
            var id = LerInteiro(evento.Campos, mapa["Id"], contexto, "Id");

            if (tabela == "HomePageInformation")
            {
                var existente = existentes.Values.OfType<HomePageInformation>()
                    .OrderBy(h => h.Id).FirstOrDefault();

                if (existente is not null)
                {
                    foreach (var coluna in colunas.Where(c => c.Name != "Id"))
                        coluna.SetValue(existente, ConverterValor(coluna, evento.Campos[mapa[coluna.Name]],
                            $"{contexto}, coluna {coluna.Name}"));

                    resultado.Atualizados++;
                    return;
                }
            }

            if (existentes.TryGetValue(id, out var atual))
            {
                foreach (var coluna in colunas.Where(c => c.Name != "Id"))
                {
                    var valor = evento.Campos[mapa[coluna.Name]];

                    // Senha vazia em um usuário já existente significa "manter a senha atual".
                    if (tabela == "Users" && coluna.Name == "Password" && string.IsNullOrWhiteSpace(valor))
                        continue;

                    coluna.SetValue(atual, ConverterValor(coluna, valor, $"{contexto}, coluna {coluna.Name}"));
                }

                resultado.Atualizados++;
                return;
            }

            var entidade = Activator.CreateInstance(Tabelas.First(t => t.Nome == tabela).Tipo)!;

            foreach (var coluna in colunas)
            {
                var valor = evento.Campos[mapa[coluna.Name]];

                if (tabela == "Users" && coluna.Name == "Password" && string.IsNullOrWhiteSpace(valor))
                    throw new BackupInvalidoException($"{contexto}: um usuário novo precisa de senha.");

                coluna.SetValue(entidade, ConverterValor(coluna, valor, $"{contexto}, coluna {coluna.Name}"));
            }

            _context.Add(entidade);
            existentes[id] = entidade;
            resultado.Inseridos++;
        }

        private async Task AplicarFotoAsync(EventoBackup evento, Dictionary<string, int>? mapa, CancellationToken ct)
        {
            if (mapa is null)
                throw new BackupInvalidoException($"Seção de fotos sem cabeçalho (linha {evento.Linha}).");

            var contexto = $"Fotos, linha {evento.Linha}";
            var servicoId = LerInteiro(evento.Campos, mapa["ServiceRequestId"], contexto, "ServiceRequestId");
            var contentType = evento.Campos[mapa["ContentType"]];
            var base64 = evento.Campos[mapa["Base64"]];

            var solicitacao = await _context.ServiceRequests.FirstOrDefaultAsync(r => r.Id == servicoId, ct);
            if (solicitacao is null)
                throw new BackupInvalidoException($"{contexto}: solicitação {servicoId} não encontrada.");

            solicitacao.PhotoData = Convert.FromBase64String(base64);
            solicitacao.PhotoContentType = contentType;
        }

        private async Task VerificarAdministradorNoBancoAsync(CancellationToken ct)
        {
            var senhas = await _context.Users.AsNoTracking()
                .Where(u => u.isAdmin && u.isActive)
                .Select(u => u.Password)
                .ToListAsync(ct);

            if (!senhas.Any(PasswordHasher.EhHash))
                throw new BackupInvalidoException(
                    "A importação deixaria o sistema sem administrador ativo com senha válida.");
        }

        private async Task AdicionarAvisoCriptografiaAsync(ImportacaoBackupResultado resultado, CancellationToken ct)
        {
            var protegidas = await _context.CompanyAccounts.AsNoTracking()
                .Where(c => c.ProtectedPassword != null && c.ProtectedPassword != string.Empty)
                .Select(c => c.ProtectedPassword!)
                .ToListAsync(ct);

            if (protegidas.Any(p => _protetor.Revelar(p) is null))
            {
                resultado.Avisos.Add(
                    "Algumas senhas de contas não puderam ser descriptografadas com a chave deste servidor. " +
                    "Para abri-las, configure a mesma variável Contas__ChaveCriptografia usada no servidor de origem.");
            }
        }

        private async Task ResetarSequenciasAsync(CancellationToken ct)
        {
            foreach (var tabela in Tabelas)
            {
                var sql =
                    $"SELECT setval(pg_get_serial_sequence('\"{tabela.Nome}\"', 'Id'), " +
                    $"COALESCE((SELECT MAX(\"Id\") FROM \"{tabela.Nome}\"), 1), " +
                    $"EXISTS (SELECT 1 FROM \"{tabela.Nome}\"));";

                await _context.Database.ExecuteSqlRawAsync(sql, ct);
            }
        }

        // =====================================================================================
        // LEITURA/ESCRITA DO CSV
        // =====================================================================================
        private async Task PercorrerAsync(Stream stream, Func<EventoBackup, Task> aoEvento, CancellationToken ct)
        {
            stream.Seek(0, SeekOrigin.Begin);

            using var leitor = new StreamReader(stream, Encoding.UTF8, true, 64 * 1024, leaveOpen: true);
            using var csv = new CsvReader(leitor, ConfiguracaoLeitura());

            string? secao = null;
            string[]? cabecalho = null;
            int ultimoIndiceTabela = -1;
            var secoesVistas = new HashSet<string>(StringComparer.Ordinal);
            var viuFormato = false;
            var viuFotosMeta = false;
            var viuResumo = false;
            var viuChecksum = false;
            var viuFim = false;
            var primeiroMarcador = true;

            while (csv.Read())
            {
                ct.ThrowIfCancellationRequested();

                var campos = csv.Parser.Record ?? Array.Empty<string>();
                var linha = csv.Parser.Row;

                if (campos.Length == 1 && campos[0].StartsWith(Prefixo, StringComparison.Ordinal))
                {
                    if (secao is not null && cabecalho is null)
                        throw new BackupInvalidoException($"A seção {secao} não tem cabeçalho (linha {linha}).");

                    var marcador = campos[0];

                    if (marcador.StartsWith(Prefixo + "FORMAT:", StringComparison.Ordinal))
                    {
                        if (!primeiroMarcador || viuFormato)
                            throw new BackupInvalidoException($"Marcador FORMAT fora de ordem (linha {linha}).");

                        var valor = marcador[(Prefixo + "FORMAT:").Length..];
                        if (valor != FormatoVersao.ToString(CultureInfo.InvariantCulture))
                            throw new BackupInvalidoException(
                                $"Versão de backup não suportada ({valor}). Esta versão do site aceita a versão {FormatoVersao}.");

                        viuFormato = true;
                        await aoEvento(new EventoBackup(TipoEventoBackup.Metadado, "FORMAT",
                            new[] { valor }, linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador.StartsWith(Prefixo + "EXPORTED:", StringComparison.Ordinal))
                    {
                        if (!viuFormato || secao is not null)
                            throw new BackupInvalidoException($"Marcador EXPORTED fora de ordem (linha {linha}).");

                        await aoEvento(new EventoBackup(TipoEventoBackup.Metadado, "EXPORTED",
                            new[] { marcador[(Prefixo + "EXPORTED:").Length..] }, linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador.StartsWith(Prefixo + "PHOTOS:", StringComparison.Ordinal))
                    {
                        if (!viuFormato || secao is not null || viuFotosMeta)
                            throw new BackupInvalidoException($"Marcador PHOTOS fora de ordem (linha {linha}).");

                        var valor = marcador[(Prefixo + "PHOTOS:").Length..];
                        if (!bool.TryParse(valor, out _))
                            throw new BackupInvalidoException($"Valor inválido para PHOTOS na linha {linha}.");

                        viuFotosMeta = true;
                        await aoEvento(new EventoBackup(TipoEventoBackup.Metadado, "PHOTOS",
                            new[] { valor }, linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador.StartsWith(Prefixo + "TABLE:", StringComparison.Ordinal))
                    {
                        if (!viuFormato || !viuFotosMeta)
                            throw new BackupInvalidoException(
                                $"A tabela aparece antes dos metadados obrigatórios (linha {linha}).");

                        if (viuResumo || secoesVistas.Contains("PHOTOS"))
                            throw new BackupInvalidoException($"Tabela depois da seção de fotos/resumo (linha {linha}).");

                        var nome = marcador[(Prefixo + "TABLE:").Length..];
                        var indice = Array.FindIndex(Tabelas, t => t.Nome == nome);

                        if (indice < 0)
                            throw new BackupInvalidoException($"Tabela desconhecida no backup: {nome} (linha {linha}).");

                        if (indice <= ultimoIndiceTabela)
                            throw new BackupInvalidoException($"Tabela {nome} fora de ordem (linha {linha}).");

                        if (!secoesVistas.Add(nome))
                            throw new BackupInvalidoException($"Tabela {nome} aparece mais de uma vez (linha {linha}).");

                        ultimoIndiceTabela = indice;
                        secao = nome;
                        cabecalho = null;
                        await aoEvento(new EventoBackup(TipoEventoBackup.InicioTabela, nome,
                            Array.Empty<string>(), linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador == Prefixo + "PHOTOS")
                    {
                        if (!viuFotosMeta)
                            throw new BackupInvalidoException(
                                $"A seção de fotos existe, mas o metadado PHOTOS está desligado (linha {linha}).");

                        if (viuResumo || !secoesVistas.Add("PHOTOS"))
                            throw new BackupInvalidoException($"Seção de fotos fora de ordem ou repetida (linha {linha}).");

                        secao = "PHOTOS";
                        cabecalho = null;
                        await aoEvento(new EventoBackup(TipoEventoBackup.InicioFotos, "PHOTOS",
                            Array.Empty<string>(), linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador == Prefixo + "SUMMARY")
                    {
                        if (!viuFormato || !viuFotosMeta)
                            throw new BackupInvalidoException(
                                $"O resumo aparece antes dos metadados obrigatórios (linha {linha}).");

                        if (viuResumo || !secoesVistas.Add("SUMMARY"))
                            throw new BackupInvalidoException($"Seção de resumo repetida (linha {linha}).");

                        viuResumo = true;
                        secao = "SUMMARY";
                        cabecalho = null;
                        await aoEvento(new EventoBackup(TipoEventoBackup.InicioResumo, "SUMMARY",
                            Array.Empty<string>(), linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador.StartsWith(Prefixo + "CHECKSUM:", StringComparison.Ordinal))
                    {
                        if (!viuResumo || viuChecksum)
                            throw new BackupInvalidoException($"Checksum fora de ordem ou repetido (linha {linha}).");

                        viuChecksum = true;
                        await aoEvento(new EventoBackup(TipoEventoBackup.Metadado, "CHECKSUM",
                            new[] { marcador[(Prefixo + "CHECKSUM:").Length..] }, linha));
                        primeiroMarcador = false;
                        continue;
                    }

                    if (marcador == Prefixo + "END")
                    {
                        if (!viuResumo || !viuChecksum)
                            throw new BackupInvalidoException($"O marcador END apareceu antes do resumo/checksum (linha {linha}).");

                        await aoEvento(new EventoBackup(TipoEventoBackup.Fim, "END",
                            Array.Empty<string>(), linha));
                        viuFim = true;
                        break;
                    }

                    throw new BackupInvalidoException($"Marcador desconhecido na linha {linha}: {marcador}");
                }

                if (secao is null)
                    throw new BackupInvalidoException($"Conteúdo antes da primeira seção (linha {linha}).");

                if (cabecalho is null)
                {
                    cabecalho = campos;
                    await aoEvento(new EventoBackup(TipoEventoBackup.Cabecalho, secao, campos, linha));
                    continue;
                }

                if (campos.Length != cabecalho.Length)
                    throw new BackupInvalidoException(
                        $"A linha {linha} da seção {secao} tem {campos.Length} campo(s); o cabeçalho tem {cabecalho.Length}.");

                await aoEvento(new EventoBackup(TipoEventoBackup.Linha, secao, campos, linha));
            }

            if (!viuFim)
                throw new BackupInvalidoException("O arquivo não termina com #ANAFIXTECH:END. Ele pode estar truncado.");

            while (csv.Read())
            {
                var campos = csv.Parser.Record ?? Array.Empty<string>();
                if (campos.Any(c => !string.IsNullOrWhiteSpace(c)))
                    throw new BackupInvalidoException("Há conteúdo depois do marcador #ANAFIXTECH:END.");
            }
        }

        private static Dictionary<string, int> ValidarCabecalho(string secao, string[] campos,
            IReadOnlyList<PropertyInfo>? colunas)
        {
            if (campos.Length == 0 || campos.Any(string.IsNullOrWhiteSpace))
                throw new BackupInvalidoException($"Cabeçalho vazio ou com coluna sem nome na seção {secao}.");

            var nomes = campos.Select(c => c.Trim()).ToArray();

            if (nomes.Distinct(StringComparer.Ordinal).Count() != nomes.Length)
                throw new BackupInvalidoException($"Cabeçalho com coluna repetida na seção {secao}.");

            if (secao == "PHOTOS")
            {
                var esperado = new[] { "ServiceRequestId", "ContentType", "Base64" };
                if (!MesmoConjunto(nomes, esperado))
                    throw new BackupInvalidoException(
                        "A seção de fotos precisa ter as colunas ServiceRequestId, ContentType e Base64.");
            }
            else if (secao == "SUMMARY")
            {
                var esperado = new[] { "Table", "Rows" };
                if (!MesmoConjunto(nomes, esperado))
                    throw new BackupInvalidoException("O resumo precisa ter as colunas Table e Rows.");
            }
            else
            {
                if (colunas is null)
                    throw new BackupInvalidoException($"Cabeçalho sem tabela na seção {secao}.");

                var esperado = colunas.Select(c => c.Name).ToArray();
                if (!MesmoConjunto(nomes, esperado))
                    throw new BackupInvalidoException(
                        $"As colunas da tabela {secao} não conferem com esta versão do sistema. " +
                        "Gere um novo backup na versão atual.");
            }

            return nomes
                .Select((nome, indice) => new { nome, indice })
                .ToDictionary(x => x.nome, x => x.indice, StringComparer.Ordinal);
        }

        private static bool MesmoConjunto(string[] nomes, string[] esperado)
        {
            if (nomes.Length != esperado.Length) return false;

            var a = new HashSet<string>(nomes, StringComparer.Ordinal);
            var b = new HashSet<string>(esperado, StringComparer.Ordinal);
            return a.SetEquals(b);
        }

        private static CsvConfiguration ConfiguracaoEscrita() => new(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = false,
            IgnoreBlankLines = true,
            Delimiter = ",",
            NewLine = "\r\n",
            TrimOptions = TrimOptions.None,
            // O arquivo é um backup fiel, não uma planilha: não altere campos que começam
            // com "=", "+", "-" ou "@" (proteção contra injeção de fórmula do Excel).
            InjectionOptions = InjectionOptions.None
        };

        private static CsvConfiguration ConfiguracaoLeitura() => new(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = false,
            IgnoreBlankLines = true,
            Delimiter = ",",
            NewLine = "\r\n",
            TrimOptions = TrimOptions.None,
            DetectColumnCountChanges = false,
            InjectionOptions = InjectionOptions.None,
            BadDataFound = args => throw new BackupInvalidoException(
                $"Dados malformados na linha {args.Context.Parser?.Row}."),
            MissingFieldFound = args => throw new BackupInvalidoException(
                $"Campo ausente na linha {args.Context.Parser?.Row}.")
        };

        private static void EscreverMarcador(CsvWriter csv, string texto)
        {
            csv.WriteField(texto);
            csv.NextRecord();
        }

        // =====================================================================================
        // CONVERSÃO DE VALORES
        // =====================================================================================
        private static object? ConverterValor(PropertyInfo propriedade, string valor, string contexto)
        {
            var tipo = Nullable.GetUnderlyingType(propriedade.PropertyType) ?? propriedade.PropertyType;
            var anulavel = Nullable.GetUnderlyingType(propriedade.PropertyType) is not null;

            if (tipo == typeof(string))
            {
                // O CSV não distingue NULL de texto vazio: a exportação grava os dois como
                // campo vazio. Como o banco aceita texto vazio em colunas marcadas com
                // [Required] (por exemplo Services.Status nos registros antigos), tratar
                // vazio como "campo obrigatório ausente" faria o próprio backup do sistema
                // ser recusado na restauração.
                if (valor.Length == 0)
                {
                    var nulabilidade = new NullabilityInfoContext().Create(propriedade);
                    return nulabilidade.WriteState == NullabilityState.Nullable ? null : string.Empty;
                }

                return valor;
            }

            if (valor.Length == 0)
            {
                if (anulavel) return null;

                throw new BackupInvalidoException($"{contexto}: campo obrigatório.");
            }

            if (tipo == typeof(int))
            {
                if (!int.TryParse(valor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inteiro))
                    throw new BackupInvalidoException($"{contexto}: número inteiro inválido ({valor}).");
                return inteiro;
            }

            if (tipo == typeof(bool))
            {
                if (bool.TryParse(valor, out var boleano)) return boleano;
                if (valor == "1") return true;
                if (valor == "0") return false;
                throw new BackupInvalidoException($"{contexto}: valor booleano inválido ({valor}).");
            }

            if (tipo == typeof(decimal))
            {
                if (!decimal.TryParse(valor, NumberStyles.Number, CultureInfo.InvariantCulture, out var numero))
                    throw new BackupInvalidoException($"{contexto}: número decimal inválido ({valor}).");
                return numero;
            }

            if (tipo == typeof(DateTime))
            {
                var formatos = new[]
                {
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
                    "yyyy-MM-dd'T'HH:mm:ss",
                    "yyyy-MM-dd HH:mm:ss"
                };

                if (!DateTime.TryParseExact(valor, formatos, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var data))
                    throw new BackupInvalidoException($"{contexto}: data/hora inválida ({valor}).");

                return DateTime.SpecifyKind(data, DateTimeKind.Unspecified);
            }

            if (tipo == typeof(DateOnly))
            {
                if (!DateOnly.TryParseExact(valor, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var data))
                    throw new BackupInvalidoException($"{contexto}: data inválida ({valor}).");
                return data;
            }

            if (tipo == typeof(Guid))
            {
                if (!Guid.TryParse(valor, out var guid))
                    throw new BackupInvalidoException($"{contexto}: Guid inválido ({valor}).");
                return guid;
            }

            if (tipo.IsEnum)
            {
                if (!Enum.TryParse(tipo, valor, true, out var enumerado) || !Enum.IsDefined(tipo, enumerado!))
                    throw new BackupInvalidoException($"{contexto}: valor inválido ({valor}).");
                return enumerado;
            }

            throw new BackupInvalidoException($"{contexto}: tipo de campo não suportado ({tipo.Name}).");
        }

        private static string Formatar(object? valor)
        {
            if (valor is null) return string.Empty;

            return valor switch
            {
                string texto => texto,
                bool boleano => boleano ? "true" : "false",
                DateTime data => data.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
                DateOnly data => data.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                decimal numero => numero.ToString(CultureInfo.InvariantCulture),
                Guid guid => guid.ToString("D"),
                Enum enumerado => enumerado.ToString(),
                IFormattable formatavel => formatavel.ToString(null, CultureInfo.InvariantCulture),
                _ => valor.ToString() ?? string.Empty
            };
        }

        private static int LerInteiro(string[] campos, int indice, string contexto, string coluna)
        {
            if (indice < 0 || indice >= campos.Length)
                throw new BackupInvalidoException($"{contexto}: coluna {coluna} não encontrada.");

            if (!int.TryParse(campos[indice], NumberStyles.Integer, CultureInfo.InvariantCulture, out var valor))
                throw new BackupInvalidoException($"{contexto}: valor inteiro inválido em {coluna} ({campos[indice]}).");

            return valor;
        }

        private static bool LerBooleano(string[] campos, int indice, string contexto, string coluna)
        {
            var valor = campos[indice];
            if (bool.TryParse(valor, out var boleano)) return boleano;
            if (valor == "1") return true;
            if (valor == "0") return false;
            throw new BackupInvalidoException($"{contexto}: valor booleano inválido em {coluna} ({valor}).");
        }

        // =====================================================================================
        // METADADOS DO EF, CONSULTAS GENÉRICAS E CHECKSUM
        // =====================================================================================
        private IReadOnlyList<PropertyInfo> ObterColunas(Type tipo)
        {
            var entidade = _context.Model.FindEntityType(tipo)
                ?? throw new InvalidOperationException($"Entidade não mapeada: {tipo.Name}.");

            return entidade.GetProperties()
                .Where(p => p.PropertyInfo is not null)
                .Select(p => p.PropertyInfo!)
                .Where(p => p.GetCustomAttribute<NotMappedAttribute>() is null)
                .Where(p => p.PropertyType != typeof(byte[]))
                .OrderBy(p => p.Name == "Id" ? 0 : 1)
                .ThenBy(p => p.Name, StringComparer.Ordinal)
                .ToList();
        }

        private async Task<Dictionary<string, HashSet<int>>> CarregarChavesDestinoAsync(CancellationToken ct)
        {
            var chaves = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);

            foreach (var tabela in Tabelas)
                chaves[tabela.Nome] = await ObterIdsAsync(tabela.Tipo, ct);

            return chaves;
        }

        private static bool ExisteChave(Dictionary<string, HashSet<int>> destino,
            Dictionary<string, HashSet<int>> arquivo, string tabela, int id)
        {
            if (destino.TryGetValue(tabela, out var destinoIds) && destinoIds.Contains(id))
                return true;

            return arquivo.TryGetValue(tabela, out var arquivoIds) && arquivoIds.Contains(id);
        }

        private Task<int> ContarGenericoAsync(Type tipo, CancellationToken ct)
            => InvocarAsync<int>(nameof(ContarGenerico), tipo, ct);

        private async Task<int> ContarGenerico<T>(CancellationToken ct) where T : class
            => await _context.Set<T>().CountAsync(ct);

        private Task<List<object>> ListarAsync(Type tipo, CancellationToken ct)
            => InvocarAsync<List<object>>(nameof(ListarGenerico), tipo, ct);

        private async Task<List<object>> ListarGenerico<T>(CancellationToken ct) where T : class
        {
            var lista = await _context.Set<T>().AsNoTracking()
                .OrderBy(e => EF.Property<int>(e, "Id"))
                .ToListAsync(ct);

            return lista.Cast<object>().ToList();
        }

        private async Task<Dictionary<int, object>> CarregarExistentesAsync(Type tipo, CancellationToken ct)
        {
            var lista = await InvocarAsync<List<object>>(nameof(ListarRastreadosGenerico), tipo, ct);
            var id = ObterColunas(tipo).First(p => p.Name == "Id");

            return lista.ToDictionary(entidade => (int)id.GetValue(entidade)!, entidade => entidade);
        }

        private async Task<List<object>> ListarRastreadosGenerico<T>(CancellationToken ct) where T : class
        {
            var lista = await _context.Set<T>()
                .OrderBy(e => EF.Property<int>(e, "Id"))
                .ToListAsync(ct);

            return lista.Cast<object>().ToList();
        }

        private async Task<HashSet<int>> ObterIdsAsync(Type tipo, CancellationToken ct)
            => await InvocarAsync<HashSet<int>>(nameof(ObterIdsGenerico), tipo, ct);

        private async Task<HashSet<int>> ObterIdsGenerico<T>(CancellationToken ct) where T : class
        {
            var ids = await _context.Set<T>().AsNoTracking()
                .Select(e => EF.Property<int>(e, "Id"))
                .ToListAsync(ct);

            return ids.ToHashSet();
        }

        private async Task<T> InvocarAsync<T>(string metodo, Type tipo, params object?[] argumentos)
        {
            var info = GetType().GetMethod(metodo, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"Método interno não encontrado: {metodo}.");

            var generico = info.MakeGenericMethod(tipo);

            try
            {
                return await (Task<T>)generico.Invoke(this, argumentos)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw; // nunca alcançado; o compilador exige.
            }
        }

        private static void ValidarChecksum(string caminho)
        {
            using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (arquivo.Length < 64)
                throw new BackupInvalidoException("O arquivo é curto demais para ser um backup válido.");

            var tamanhoCauda = (int)Math.Min(1024, arquivo.Length);
            arquivo.Seek(-tamanhoCauda, SeekOrigin.End);

            var cauda = new byte[tamanhoCauda];
            arquivo.ReadExactly(cauda);

            var marcador = Encoding.ASCII.GetBytes(Prefixo + "CHECKSUM:");
            var indiceMarcador = cauda.AsSpan().LastIndexOf(marcador);

            if (indiceMarcador < 0)
                throw new BackupInvalidoException(
                    "O arquivo não tem o checksum de segurança. Gere o backup novamente por esta página.");

            var inicioChecksum = arquivo.Length - tamanhoCauda + indiceMarcador;
            var fimLinhaRelativo = Array.IndexOf(cauda, (byte)'\n', indiceMarcador);

            if (fimLinhaRelativo < 0)
                throw new BackupInvalidoException("O checksum do arquivo está incompleto.");

            var linhaChecksum = Encoding.ASCII
                .GetString(cauda, indiceMarcador, fimLinhaRelativo - indiceMarcador)
                .TrimEnd('\r');

            var prefixoChecksum = Prefixo + "CHECKSUM:";
            if (!linhaChecksum.StartsWith(prefixoChecksum, StringComparison.Ordinal))
                throw new BackupInvalidoException("O checksum do arquivo está em formato inválido.");

            var hex = linhaChecksum[prefixoChecksum.Length..].Trim();
            if (hex.Length != 64)
                throw new BackupInvalidoException("O checksum do arquivo está incompleto.");

            var depois = Encoding.ASCII
                .GetString(cauda, fimLinhaRelativo + 1, cauda.Length - fimLinhaRelativo - 1)
                .Trim();

            if (depois != Prefixo + "END")
                throw new BackupInvalidoException("O arquivo não termina corretamente com #ANAFIXTECH:END.");

            arquivo.Seek(0, SeekOrigin.Begin);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long restante = inicioChecksum;

            while (restante > 0)
            {
                var lidos = arquivo.Read(buffer, 0, (int)Math.Min(buffer.Length, restante));
                if (lidos <= 0)
                    throw new BackupInvalidoException("Não foi possível ler o arquivo para conferir o checksum.");

                hash.AppendData(buffer, 0, lidos);
                restante -= lidos;
            }

            var calculado = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(calculado, hex, StringComparison.OrdinalIgnoreCase))
                throw new BackupInvalidoException(
                    "O checksum não confere. O arquivo foi alterado ou está corrompido; a importação não foi feita.");
        }

        private sealed record TabelaBackup(Type Tipo, string Nome, string Rotulo);

        private sealed record UsuarioArquivo(bool Admin, bool Ativo, string? Senha);

        private sealed record UsuarioEfetivo(bool Admin, bool Ativo, string Senha);

        private sealed class PlanoImportacao
        {
            public Dictionary<string, int> Contagens { get; set; } = new(StringComparer.Ordinal);
            public HashSet<int> Fotos { get; } = new();
            public int TotalFotos { get; set; }
            public bool IncluiFotos { get; set; }
        }

        private enum TipoEventoBackup
        {
            Metadado,
            InicioTabela,
            Cabecalho,
            Linha,
            InicioFotos,
            InicioResumo,
            Fim
        }

        private sealed record EventoBackup(TipoEventoBackup Tipo, string Nome, string[] Campos, int Linha);

        // Stream que calcula SHA-256 de tudo que passa por ele, sem alterar os bytes.
        private sealed class HashingWriteStream : Stream
        {
            private readonly Stream _destino;
            private readonly IncrementalHash _hash;
            private readonly bool _leaveOpen;

            public HashingWriteStream(Stream destino, IncrementalHash hash, bool leaveOpen)
            {
                _destino = destino;
                _hash = hash;
                _leaveOpen = leaveOpen;
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush() => _destino.Flush();

            public override Task FlushAsync(CancellationToken cancellationToken) => _destino.FlushAsync(cancellationToken);

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                _hash.AppendData(buffer, offset, count);
                _destino.Write(buffer, offset, count);
            }

            public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                _hash.AppendData(buffer, offset, count);
                await _destino.WriteAsync(buffer.AsMemory(offset, count), cancellationToken);
            }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _hash.AppendData(buffer.Span);
                await _destino.WriteAsync(buffer, cancellationToken);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && !_leaveOpen)
                    _destino.Dispose();

                base.Dispose(disposing);
            }

            public override async ValueTask DisposeAsync()
            {
                if (!_leaveOpen)
                    await _destino.DisposeAsync();

                await base.DisposeAsync();
            }
        }
    }
}
