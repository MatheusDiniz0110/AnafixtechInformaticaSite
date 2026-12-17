using AnafixtechInformaticaSite.Models; // as classes (entidades) que viram tabelas
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;    // DbContext, DbSet e ModelConfigurationBuilder

namespace AnafixtechInformaticaSite.Data
{
    // O "AppDbContext" é a ponte entre o C# e o PostgreSQL: cada DbSet abaixo vira uma tabela.
    // IDataProtectionKeyContext permite guardar as chaves do anti-forgery no banco.
    public class AppDbContext : DbContext, IDataProtectionKeyContext
    {
        // Recebe as opções (string de conexão etc.) configuradas no Program.cs e repassa ao DbContext.
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        // ---------- Tabelas que já existiam no seu projeto ----------
        // Uma única linha que representa a tabela inteira do banco de dados
        public DbSet<HomePageInformation> HomePageInformation { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<Service> Services { get; set; }

        // ---------- Tabelas novas da dashboard (espelham as entidades do Base44) ----------
        public DbSet<ServiceOrder> ServiceOrders { get; set; }               // ordens de serviço
        public DbSet<StatusHistoryEntry> StatusHistory { get; set; }         // histórico de status das OS
        public DbSet<FinancialEntry> FinancialEntries { get; set; }          // lançamentos financeiros
        public DbSet<FinancialSuggestion> FinancialSuggestions { get; set; } // sugestões de entrada (esperam o OK)
        public DbSet<StockItem> StockItems { get; set; }                     // peças do estoque
        public DbSet<Agendamento> Agendamentos { get; set; }                 // compromissos da agenda
        public DbSet<HorarioDisponivel> HorariosDisponiveis { get; set; }    // horários disponíveis
        public DbSet<SupportTicket> SupportTickets { get; set; }             // tickets de suporte
        public DbSet<Notification> Notifications { get; set; }              // notificações do painel
        public DbSet<ServiceRequest> ServiceRequests { get; set; }          // solicitações públicas do site
        public DbSet<CompanyAccount> CompanyAccounts { get; set; }          // contas e assinaturas da empresa
        public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }    // chaves do anti-forgery/cookies

        // Regras gerais aplicadas a TODAS as propriedades de um tipo, em todas as tabelas.
        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            // Todo decimal (dinheiro) é gravado com 18 dígitos e 2 casas decimais.
            configurationBuilder.Properties<decimal>().HavePrecision(18, 2);

            // Datas e horas são gravadas como "timestamp without time zone" (hora de parede).
            // O Npgsql mapeia DateTime para "timestamp with time zone" por padrão e só aceita
            // valores com Kind=Utc. A aplicação inteira trabalha com a hora de Brasília
            // (Clock.Now devolve Kind=Unspecified), então o tipo sem fuso preserva o valor
            // exato que o usuário vê, sem conversões.
            configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp without time zone");

            // Cada enum é gravado como TEXTO (ex.: "InProgress") em vez de número:
            // fica legível ao consultar o banco no SSMS e não quebra se a ordem do enum mudar.
            configurationBuilder.Properties<OrderStatus>().HaveConversion<string>();
            configurationBuilder.Properties<UrgencyLevel>().HaveConversion<string>();
            configurationBuilder.Properties<OrderPaymentStatus>().HaveConversion<string>();
            configurationBuilder.Properties<PaymentMethod>().HaveConversion<string>();
            configurationBuilder.Properties<EntryType>().HaveConversion<string>();
            configurationBuilder.Properties<EntryOrigin>().HaveConversion<string>();
            configurationBuilder.Properties<SuggestionStatus>().HaveConversion<string>();
            configurationBuilder.Properties<AgendamentoTipo>().HaveConversion<string>();
            configurationBuilder.Properties<AgendamentoStatus>().HaveConversion<string>();
            configurationBuilder.Properties<SlotStatus>().HaveConversion<string>();
            configurationBuilder.Properties<TicketPriority>().HaveConversion<string>();
            configurationBuilder.Properties<TicketStatus>().HaveConversion<string>();
            configurationBuilder.Properties<NotificationType>().HaveConversion<string>();
            configurationBuilder.Properties<RequestStatus>().HaveConversion<string>();
            configurationBuilder.Properties<BillingCycle>().HaveConversion<string>();
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Sugestões: uma OS pode ter várias decisões no histórico, mas só UMA pendente.
            // O índice parcial (WHERE Status = 'Pendente') é criado por SQL na migration,
            // porque a configuração fluente do EF não consegue expressar um filtro assim.
            modelBuilder.Entity<FinancialSuggestion>()
                .HasIndex(x => x.ServiceOrderId);
            modelBuilder.Entity<FinancialSuggestion>()
                .HasIndex(x => x.Status);

            // Token de concorrência: se duas abas aprovarem a mesma sugestão, a segunda
            // gravação falha (DbUpdateConcurrencyException) em vez de criar outra entrada.
            modelBuilder.Entity<FinancialSuggestion>()
                .Property(x => x.Token)
                .IsConcurrencyToken();
        }
    }
}