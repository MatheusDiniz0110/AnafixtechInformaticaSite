using AnafixtechInformaticaSite.Data;
using AnafixtechInformaticaSite.Models;
using AnafixtechInformaticaSite.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnafixtechInformaticaSite.Tests;

// Testes do backup/restauração em CSV. Todos os dados são fictícios.
public class DatabaseBackupServiceTests
{
    private static DatabaseBackupService Servico(AppDbContext db) => new(
        db,
        NullLogger<DatabaseBackupService>.Instance,
        new AccountSecretProtector(new ConfigurationBuilder().Build()));

    private static User NovoAdmin() => new()
    {
        Username = "admin-ficticio",
        Name = "Admin Ficticio",
        Email = "admin.ficticio@example.test",
        Password = PasswordHasher.Hash("senha-ficticia-123"),
        isAdmin = true,
        isActive = true
    };

    private static Service NovoServico(string titulo = "Manutencao ficticia") => new()
    {
        Class = "Manutencao",
        Title = titulo,
        Description = "Servico usado apenas em testes automatizados.",
        Price = 150m,
        Status = "ativo"
    };

    private static async Task<MemoryStream> ExportarAsync(AppDbContext origem, bool comFotos = true)
    {
        var memoria = new MemoryStream();
        await Servico(origem).ExportarAsync(memoria, comFotos);
        memoria.Position = 0;
        return memoria;
    }

    [Fact]
    public async Task ExportarEImportar_DeveRestaurarTabelasIdsEFoto()
    {
        using var origem = TestHelpers.NovoBanco();

        var admin = NovoAdmin();
        origem.Users.Add(admin);

        var servico = NovoServico();
        origem.Services.Add(servico);
        origem.SaveChanges();

        var os = new ServiceOrder
        {
            ClientName = "Cliente Ficticio",
            ClientEmail = "cliente.ficticio@example.test",
            ClientPhone = "11999999999",
            ProductName = "Notebook de teste",
            ProblemDescription = "Problema ficticio usado apenas em testes.",
            Status = OrderStatus.Completed,
            FinalPrice = 150m,
            ServiceId = servico.Id,
            CreatedAt = new DateTime(2026, 1, 1, 9, 0, 0),
            UpdatedAt = new DateTime(2026, 1, 2, 10, 0, 0)
        };
        origem.ServiceOrders.Add(os);
        origem.SaveChanges();

        var foto = new byte[] { 1, 2, 3, 4, 5, 6, 7 };
        origem.ServiceRequests.Add(new ServiceRequest
        {
            UserId = admin.Id,
            ServiceId = servico.Id,
            ServiceOrderId = os.Id,
            ContactName = "Cliente Ficticio",
            ContactEmail = "cliente.ficticio@example.test",
            ContactPhone = "11999999999",
            Device = "Notebook de teste",
            Description = "Solicitacao ficticia de teste.",
            Status = RequestStatus.Pending,
            RequestDate = new DateTime(2026, 1, 1, 8, 0, 0),
            PhotoData = foto,
            PhotoContentType = "image/png"
        });

        origem.FinancialEntries.Add(new FinancialEntry
        {
            Data = new DateOnly(2026, 1, 2),
            Tipo = EntryType.Entrada,
            Categoria = "Servico de Manutencao",
            Descricao = "Lancamento ficticio de teste",
            Valor = 150m,
            FormaPagamento = PaymentMethod.Pix,
            Origem = EntryOrigin.OS,
            Socio = "Empresa",
            ServiceOrderId = os.Id,
            CreatedAt = new DateTime(2026, 1, 2, 10, 30, 0)
        });

        origem.SaveChanges();

        await using var backup = await ExportarAsync(origem);

        using var destino = TestHelpers.NovoBanco();
        var resultado = await Servico(destino).ImportarAsync(backup);

        Assert.Equal(1, resultado.TotalFotos);
        Assert.Equal(5, resultado.TotalInseridos);
        Assert.Equal(0, resultado.TotalAtualizados);

        var usuario = Assert.Single(destino.Users);
        Assert.Equal(admin.Id, usuario.Id);
        Assert.True(usuario.isAdmin);
        Assert.True(usuario.isActive);
        Assert.True(PasswordHasher.EhHash(usuario.Password));

        var servicoRestaurado = Assert.Single(destino.Services);
        Assert.Equal(servico.Id, servicoRestaurado.Id);
        Assert.Equal(servico.Title, servicoRestaurado.Title);

        var osRestaurada = Assert.Single(destino.ServiceOrders);
        Assert.Equal(os.Id, osRestaurada.Id);
        Assert.Equal(OrderStatus.Completed, osRestaurada.Status);
        Assert.Equal(servico.Id, osRestaurada.ServiceId);

        var solicitacao = Assert.Single(destino.ServiceRequests);
        Assert.Equal("image/png", solicitacao.PhotoContentType);
        Assert.Equal(foto, solicitacao.PhotoData);

        var entrada = Assert.Single(destino.FinancialEntries);
        Assert.Equal(os.Id, entrada.ServiceOrderId);
        Assert.Equal(EntryType.Entrada, entrada.Tipo);
        Assert.Equal(new DateOnly(2026, 1, 2), entrada.Data);
    }

    [Fact]
    public async Task Importar_DeveAceitarServicoComStatusVazio()
    {
        // O seed do catálogo grava Status vazio e o painel trata vazio como ativo.
        // Restaurar o próprio backup não pode recusar esse valor.
        using var origem = TestHelpers.NovoBanco();
        origem.Users.Add(NovoAdmin());

        var servico = NovoServico();
        servico.Status = string.Empty;
        origem.Services.Add(servico);
        origem.SaveChanges();

        await using var backup = await ExportarAsync(origem, comFotos: false);

        using var destino = TestHelpers.NovoBanco();
        await Servico(destino).ImportarAsync(backup);

        Assert.Equal(string.Empty, Assert.Single(destino.Services).Status);
    }

    [Fact]
    public async Task Importar_DeveMesclarPorIdEPreservarRegistrosForaDoArquivo()
    {
        using var origem = TestHelpers.NovoBanco();
        origem.Users.Add(NovoAdmin());
        var servico = NovoServico("Titulo novo vindo do backup");
        origem.Services.Add(servico);
        origem.SaveChanges();

        await using var backup = await ExportarAsync(origem, comFotos: false);

        using var destino = TestHelpers.NovoBanco();

        // Mesmo Id do arquivo: precisa ser atualizado.
        destino.Services.Add(new Service
        {
            Id = servico.Id,
            Class = "Antiga",
            Title = "Titulo antigo",
            Description = "Descricao antiga.",
            Price = 1m,
            Status = "inativo"
        });

        // Id que não existe no arquivo: precisa continuar intacto.
        var extra = NovoServico("Servico somente do destino");
        extra.Id = servico.Id + 10;
        destino.Services.Add(extra);
        destino.SaveChanges();

        var resultado = await Servico(destino).ImportarAsync(backup);

        Assert.Equal(1, resultado.TotalInseridos);  // usuário novo
        Assert.Equal(1, resultado.TotalAtualizados); // serviço com o mesmo Id

        var atualizado = destino.Services.Single(s => s.Id == servico.Id);
        Assert.Equal("Titulo novo vindo do backup", atualizado.Title);
        Assert.Equal("Manutencao", atualizado.Class);
        Assert.Contains(destino.Services, s => s.Title == "Servico somente do destino");
    }

    [Fact]
    public async Task Importar_DeveRecusarArquivoAdulteradoSemAlterarNada()
    {
        using var origem = TestHelpers.NovoBanco();
        origem.Users.Add(NovoAdmin());
        origem.Services.Add(NovoServico());
        origem.SaveChanges();

        await using var backup = await ExportarAsync(origem, comFotos: false);
        var bytes = backup.ToArray();

        // Altera um byte do conteúdo; o checksum do rodapé deixa de conferir.
        bytes[40] ^= 0x01;

        using var destino = TestHelpers.NovoBanco();
        await using var adulterado = new MemoryStream(bytes);

        var erro = await Assert.ThrowsAsync<BackupInvalidoException>(
            () => Servico(destino).ImportarAsync(adulterado));

        Assert.Contains("checksum", erro.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(destino.Users);
        Assert.Empty(destino.Services);
    }

    [Fact]
    public async Task Importar_DeveRecusarBackupQueDeixariaOSistemaSemAdminAtivo()
    {
        using var origem = TestHelpers.NovoBanco();

        var admin = NovoAdmin();
        admin.isActive = false; // o backup não tem nenhum administrador ativo com senha válida
        origem.Users.Add(admin);
        origem.SaveChanges();

        await using var backup = await ExportarAsync(origem, comFotos: false);

        using var destino = TestHelpers.NovoBanco();
        var erro = await Assert.ThrowsAsync<BackupInvalidoException>(
            () => Servico(destino).ImportarAsync(backup));

        Assert.Contains("administrador", erro.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(destino.Users);
    }
}
