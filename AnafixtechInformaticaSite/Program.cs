// =============================================================================================
// Program.cs — ponto de partida da aplicação.
// Aqui ficam: banco de dados, autenticação (JWT), segurança e o "cano" por onde cada
// requisição passa (middlewares), na ordem em que são executados.
// =============================================================================================
using AnafixtechInformaticaSite.Data;
using AnafixtechInformaticaSite.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using System.Net;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Limite único para upload. Usado tanto pelo Kestrel quanto pelo ASP.NET (FormOptions),
// para os dois não divergirem e o formulário não quebrar por um limite menor.
const int limiteUploadBytes = 6 * 1024 * 1024; // 6 MB de imagem + folga para o multipart.

// ---------------------------------------------------------------------------------------------
// 0) Kestrel e porta do serviço
// Em produção (Render, por exemplo), a plataforma informa a porta na variável PORT e espera
// que a aplicação escute em 0.0.0.0. Em desenvolvimento nada muda: o launchSettings continua
// mandando nas portas 5290/7186.
//
// AddServerHeader=false evita anunciar "Kestrel" em toda resposta. Isso não é uma defesa por
// si só, mas reduz informação gratuita para quem está procurando alvos fáceis.
// ---------------------------------------------------------------------------------------------
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;

    // Folga de 512 KB acima do arquivo para os campos e limites do multipart.
    options.Limits.MaxRequestBodySize = limiteUploadBytes + (512 * 1024);
    options.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    options.Limits.MaxRequestLineSize = 8 * 1024;
});

var portaPublica = Environment.GetEnvironmentVariable("PORT");
if (int.TryParse(portaPublica, out var porta))
{
    // Endpoint explícito: ignora a porta padrão 8080 que a imagem do .NET define.
    builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(porta));
}

// ---------------------------------------------------------------------------------------------
// 1) MVC (controllers + views)
// ---------------------------------------------------------------------------------------------
// Filtro global: todo POST/PUT/PATCH/DELETE precisa do token anti-falsificação.
// Os formulários com asp-action geram o token automaticamente; controllers que já tinham
// [AutoValidateAntiforgeryToken] continuam funcionando (o filtro repetido é inofensivo).
builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));

// Criptografia das senhas guardadas na aba "Contas".
// A chave é lida de "Contas:ChaveCriptografia" (variável de ambiente Contas__ChaveCriptografia).
// Sem a chave, o cadastro de senha é recusado com uma mensagem clara — nunca gravamos texto puro.
builder.Services.AddSingleton<AccountSecretProtector>();

// Endereço público canônico do site (canonical, OG e sitemap). Em produção vem de configuração;
// em desenvolvimento usa o Host da requisição apenas para facilitar o trabalho local.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SiteUrlService>();

// As chaves de Data Protection (anti-forgery e cookies) ficam no banco. Sem isso, um redeploy
// troca as chaves e desloga todo mundo / invalida formulários abertos.
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<AppDbContext>()
    .SetApplicationName("AnafixtechInformaticaSite");

// Limite do tamanho de upload (foto do equipamento no formulário de solicitação).
// O formulário aceita imagens de até 5 MB; o limite do servidor fica um pouco acima disso.
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = limiteUploadBytes;
});

// ---------------------------------------------------------------------------------------------
// 2) Banco de dados
// A string de conexão NÃO fica no código nem no appsettings versionado:
//   - desenvolvimento: user secrets (dotnet user-secrets)
//   - produção: variável de ambiente ConnectionStrings__DefaultConnection
// ---------------------------------------------------------------------------------------------
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

// Algumas plataformas expõem a URL do PostgreSQL em DATABASE_URL em vez de
// ConnectionStrings__DefaultConnection. Aceitamos as duas para não depender do nome exato.
if (string.IsNullOrWhiteSpace(connectionString))
{
    connectionString = builder.Configuration["DATABASE_URL"];
}

if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "String de conexão ausente. Configure 'ConnectionStrings:DefaultConnection' " +
        "via user secrets (desenvolvimento) ou variável de ambiente ConnectionStrings__DefaultConnection (produção).");
}

// O Render entrega a conexão no formato postgres://usuario:senha@host/banco?sslmode=require.
// O Npgsql só entende o formato chave=valor, então convertemos quando necessário.
connectionString = ConnectionStringHelper.Normalizar(connectionString);

// Fora do desenvolvimento o banco NÃO está na mesma máquina: o contêiner do Render não tem
// PostgreSQL em localhost. Se a conexão apontar para lá, é sinal de que a variável de ambiente
// não chegou ao serviço. Falhar aqui deixa o erro claro no log do deploy, em vez de o site
// subir e devolver 500 em todas as páginas.
var bancoConfigurado = new NpgsqlConnectionStringBuilder(connectionString);

if (!builder.Environment.IsDevelopment() &&
    (bancoConfigurado.Host is "localhost" or "127.0.0.1" or "::1"))
{
    throw new InvalidOperationException(
        "A conexão do banco aponta para localhost, mas em produção o PostgreSQL é externo. " +
        "No Render, defina a variável ConnectionStrings__DefaultConnection com a Internal Database URL " +
        "do banco (aba Environment do Web Service) e faça um novo deploy.");
}

// ---------------------------------------------------------------------------------------------
// 2.1) Configurações obrigatórias em produção
// A aplicação para na subida se faltar segredo ou endereço público. É melhor ver o erro no log
// do deploy do que descobrir depois que o site está no ar com proteção incompleta.
// NENHUM valor é impresso: as mensagens falam só o nome da variável.
// ---------------------------------------------------------------------------------------------
if (!builder.Environment.IsDevelopment())
{
    var chaveContas = builder.Configuration["Contas:ChaveCriptografia"];
    if (string.IsNullOrWhiteSpace(chaveContas) || chaveContas.Length < 16)
    {
        throw new InvalidOperationException(
            "Contas:ChaveCriptografia ausente ou curta demais (mínimo 16 caracteres). " +
            "Defina Contas__ChaveCriptografia no ambiente e faça um novo deploy.");
    }

    var enderecoPublico = builder.Configuration["Site:BaseUrl"] ?? builder.Configuration["SiteUrl"];
    SiteUrlService.ValidarBaseUrl(enderecoPublico);
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

// Regras financeiras das OS ficam num serviço só, para não ter conta repetida
// em várias actions do DashboardController (ver Services/OsFinancialService.cs).
builder.Services.AddScoped<OsFinancialService>();

// Backup/restauração do banco em um único CSV (aba "Banco de dados" da dashboard).
builder.Services.AddScoped<DatabaseBackupService>();

// ---------------------------------------------------------------------------------------------
// 3) Autenticação JWT
// A chave de assinatura também é segredo: user secrets / variável Jwt__SecretKey.
// Se ela faltar, a aplicação para na inicialização — é melhor falhar agora do que rodar
// com uma chave fraca ou vazia e permitir que alguém falsifique um token de administrador.
// ---------------------------------------------------------------------------------------------
var jwtSecret = builder.Configuration["Jwt:SecretKey"];

if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < 32)
{
    throw new InvalidOperationException(
        "Chave JWT ausente ou curta demais. Configure 'Jwt:SecretKey' (mínimo 32 caracteres) " +
        "via user secrets (desenvolvimento) ou variável de ambiente Jwt__SecretKey (produção).");
}

var key = Encoding.UTF8.GetBytes(jwtSecret);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = "Bearer";
    options.DefaultChallengeScheme = "Bearer";
}).AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
    options.SaveToken = true;

    // O token chega em um cookie HttpOnly chamado "access_token".
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            ctx.Token = ctx.Request.Cookies["access_token"];
            return Task.CompletedTask;
        },

        // Antes, uma página restrita respondia 401 em branco. Agora o visitante é levado
        // ao login. Para chamadas /api mantemos o 401, que é o comportamento esperado por
        // clientes que não são navegadores.
        OnChallenge = ctx =>
        {
            // Cancela a resposta 401 padrão do JwtBearer para montarmos o redirecionamento.
            ctx.HandleResponse();

            if (ctx.Response.HasStarted) return Task.CompletedTask;

            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            var destino = $"{ctx.Request.Path}{ctx.Request.QueryString}";
            var urlLogin = destino is "/" or ""
                ? "/Account/Login"
                : QueryHelpers.AddQueryString("/Account/Login", "returnUrl", destino);

            ctx.Response.StatusCode = StatusCodes.Status302Found;
            ctx.Response.Headers.Location = urlLogin;
            return Task.CompletedTask;
        }
    };

    options.TokenValidationParameters = new TokenValidationParameters
    {
        // CORREÇÃO DE SEGURANÇA: antes estava "false", o que desligava a conferência da
        // assinatura do token. Com isso, qualquer pessoa conseguia montar um token dizendo
        // "sou Admin" e entrar na dashboard. Agora a assinatura é conferida de verdade.
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),

        // Não usamos emissor (issuer) nem público (audience) personalizados.
        ValidateIssuer = false,
        ValidateAudience = false,

        // Confere a data de expiração do token (2 horas, definidas no TokenService).
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromMinutes(1) // pequena tolerância de relógio
    };
});

// ---------------------------------------------------------------------------------------------
// 4) Autorização por perfil
// ---------------------------------------------------------------------------------------------
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
    options.AddPolicy("User", policy => policy.RequireRole("User"));
});

var app = builder.Build();

// Mostra no log para onde o site está tentando conectar (sem senha). Ajuda a diagnosticar
// variável de ambiente ausente ou apontando para o banco errado.
app.Logger.LogInformation(
    "PostgreSQL: {Host}:{Port}/{Database} (SSL: {SslMode})",
    bancoConfigurado.Host, bancoConfigurado.Port, bancoConfigurado.Database, bancoConfigurado.SslMode);

// ---------------------------------------------------------------------------------------------
// 4.1) Migrações e dados iniciais (opcional)
// Em produção, a imagem final não tem o SDK nem o dotnet-ef, então não dá para rodar
// "dotnet ef database update" dentro do contêiner. Com Database__MigrateOnStartup=true, a
// aplicação aplica as migrations pendentes ao iniciar. Em desenvolvimento fica desligado:
// use "dotnet ef database update".
//
// Logo depois, o banco novo recebe os serviços do catálogo e a conta admin configurada no
// ambiente. Tudo é idempotente: rodar de novo não duplica serviços nem usuários.
// ---------------------------------------------------------------------------------------------
if (builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var escopo = app.Services.CreateScope();
    var banco = escopo.ServiceProvider.GetRequiredService<AppDbContext>();
    banco.Database.Migrate();

    StartupDataSeeder.SeedReferenceData(banco, app.Logger);
    StartupDataSeeder.EnsureAdmin(banco, builder.Configuration, app.Logger);
}

// ---------------------------------------------------------------------------------------------
// 5) Cabeçalhos de segurança em TODAS as respostas
//    - X-Content-Type-Options: impede o navegador de "adivinhar" o tipo de um arquivo.
//    - X-Frame-Options: impede que o site seja colocado dentro de um iframe (clickjacking).
//    - Referrer-Policy: não vaza a URL completa para sites externos.
//    - Permissions-Policy: desliga recursos que o site não usa (câmera, microfone...).
// ---------------------------------------------------------------------------------------------
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

    await next();
});

// ---------------------------------------------------------------------------------------------
// 6) Atrás de proxy reverso (Cloudflare Tunnel em casa, Render em produção)
// O proxy entrega a requisição em http, mas avisa no cabeçalho X-Forwarded-Proto que o
// visitante veio por HTTPS. Sem isso, o ASP.NET acharia que o acesso é inseguro e entraria
// em loop de redirecionamento.
//
// - Desenvolvimento: confiamos só no loopback (cloudflared roda na mesma máquina).
// - Produção: o contêiner só recebe tráfego pelo proxy da plataforma, então aceitamos os
//   cabeçalhos de qualquer proxy. Listas vazias = sem restrição de origem.
// ---------------------------------------------------------------------------------------------
var forwardedOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedOptions.KnownProxies.Clear();
forwardedOptions.KnownIPNetworks.Clear(); // API atual; KnownNetworks está obsoleto no .NET 10.

if (app.Environment.IsDevelopment())
{
    forwardedOptions.KnownProxies.Add(IPAddress.Loopback);     // 127.0.0.1
    forwardedOptions.KnownProxies.Add(IPAddress.IPv6Loopback); // ::1
}

app.UseForwardedHeaders(forwardedOptions);

// ---------------------------------------------------------------------------------------------
// 7) Pipeline HTTP
// ---------------------------------------------------------------------------------------------
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error"); // página amigável de erro
    app.UseHsts();                          // força HTTPS no navegador (produção)
}

app.UseHttpsRedirection();

// Arquivos públicos de wwwroot (como /robots.txt) são servidos diretamente do disco,
// antes do endpoint routing. Isso evita que uma action do MVC intercepte esses arquivos.
app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

