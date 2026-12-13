using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PortafolioApi.Controllers;
using PortafolioApi.Data;
using PortafolioApi.Repositories;
using PortafolioApi.Services;
using QuestPDF.Infrastructure;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// ==========================================
// PUERTO RAILWAY
// ==========================================

var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// ==========================================
// BASE DE DATOS
// ==========================================

var connectionString = BuildConnectionString(builder.Configuration);

builder.Services.AddDbContext<PortafolioDbContext>(options =>
    options.UseNpgsql(connectionString)
);


// ==========================================
// REPOSITORIES
// ==========================================

builder.Services.AddScoped<IDatosPersonalesRepository, DatosPersonalesRepository>();
builder.Services.AddScoped<IExperienciaLaboralRepository, ExperienciaLaboralRepository>();
builder.Services.AddScoped<IEstudioRepository, EstudioRepository>();
builder.Services.AddScoped<ITecnologiaRepository, TecnologiaRepository>();
builder.Services.AddScoped<IRedSocialRepository, RedSocialRepository>();
builder.Services.AddScoped<IFotoRepository, FotoRepository>();


// ==========================================
// SERVICES
// ==========================================

builder.Services.AddScoped<IDatosPersonalesService, DatosPersonalesService>();
builder.Services.AddScoped<IExperienciaLaboralService, ExperienciaLaboralService>();
builder.Services.AddScoped<IEstudioService, EstudioService>();
builder.Services.AddScoped<ITecnologiaService, TecnologiaService>();
builder.Services.AddScoped<IRedSocialService, RedSocialService>();
builder.Services.AddScoped<IFotoService, FotoService>();

builder.Services.AddSingleton<IPortfolioCacheService, PortfolioCacheService>();
builder.Services.AddScoped<IHojaVidaService, HojaVidaService>();
builder.Services.AddScoped<IPdfService, PdfService>();
builder.Services.AddScoped<IPortfolioContextService, PortfolioContextService>();
builder.Services.AddScoped<IGeminiChatService, GeminiChatService>();
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
builder.Services.AddScoped<IJobScraperService, JobScraperService>();
builder.Services.AddScoped<ILeadAnalyzerService, LeadAnalyzerService>();
builder.Services.AddScoped<IEmailSenderService, EmailSenderService>();
builder.Services.AddScoped<IWhatsAppService, WhatsAppService>();
builder.Services.AddHostedService<LeadHunterBackgroundService>();


// ==========================================
// CACHE / COMPRESIÓN / HTTP CLIENT / RATE LIMITING
// ==========================================

builder.Services.AddMemoryCache();

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

builder.Services.AddHttpClient(GeminiChatService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});

builder.Services.AddHttpClient(JobScraperService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("PortafolioLeadHunter/1.0 (+https://luisangelcordoba.com)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});

builder.Services.AddHttpClient(JobScraperService.BrowserHttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "es-CO,es;q=0.9");
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
});

builder.Services.AddHttpClient(WhatsAppService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Has superado el límite de 8 peticiones por minuto. Intenta nuevamente en un momento." },
            cancellationToken);
    };

    options.AddPolicy(PortfolioChatController.RateLimitPolicyName, httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: clientIp,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });

    options.AddPolicy(AnalyticsController.VisitRateLimitPolicyName, httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: clientIp,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });
});


// ==========================================
// CONTROLLERS / SWAGGER
// ==========================================

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();


// ==========================================
// CORS
// ==========================================

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});


// ==========================================
// QUEST PDF
// ==========================================

QuestPDF.Settings.License = LicenseType.Community;


// ==========================================
// BUILD APP
// ==========================================

var app = builder.Build();


// ==========================================
// MIDDLEWARE
// ==========================================

app.UseForwardedHeaders();

app.UseResponseCompression();

app.UseSwagger();
app.UseSwaggerUI();

app.UseCors("AllowAll");

app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) &&
        context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        if (context.Request.Path.StartsWithSegments("/api/analytics", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Path.StartsWithSegments("/api/whatsapp", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Path.Equals("/api/HojaVida/pdf", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.CacheControl = "no-store";
        }
        else
        {
            context.Response.Headers.CacheControl = "public, max-age=3600";
        }
    }

    await next();
});

app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapGet("/health/db", async (PortafolioDbContext db) =>
{
    var canConnect = await db.Database.CanConnectAsync();
    return canConnect
        ? Results.Ok(new { status = "ok", database = "connected" })
        : Results.Json(new { status = "error", database = "disconnected" }, statusCode: 503);
});


// ==========================================
// RUN
// ==========================================

app.Run();


static string BuildConnectionString(IConfiguration configuration)
{
    var raw = configuration["DATABASE_URL"];

    if (string.IsNullOrWhiteSpace(raw))
    {
        raw = configuration.GetConnectionString("DefaultConnection");
    }

    if (!string.IsNullOrWhiteSpace(raw))
    {
        raw = raw.Trim().Trim('"', '\'');

        if (raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(raw);
            var csb = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
                SslMode = SslMode.Prefer
            };

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var userInfo = uri.UserInfo.Split(':', 2);
                csb.Username = Uri.UnescapeDataString(userInfo[0]);
                if (userInfo.Length > 1)
                {
                    csb.Password = Uri.UnescapeDataString(userInfo[1]);
                }
            }

            if (!string.IsNullOrEmpty(uri.Query))
            {
                var query = QueryHelpers.ParseQuery(uri.Query);
                if (query.TryGetValue("sslmode", out var sslModeValues))
                {
                    var sslModeRaw = sslModeValues.ToString().Replace("-", "");
                    if (Enum.TryParse<SslMode>(sslModeRaw, ignoreCase: true, out var sslMode))
                    {
                        csb.SslMode = sslMode;
                    }
                }
            }

            return csb.ConnectionString;
        }

        return raw;
    }

    var pgHost = configuration["PGHOST"];
    if (!string.IsNullOrWhiteSpace(pgHost))
    {
        var csb = new NpgsqlConnectionStringBuilder
        {
            Host = pgHost.Trim(),
            Port = int.TryParse(configuration["PGPORT"], out var pgPort) ? pgPort : 5432,
            Database = configuration["PGDATABASE"] ?? "railway",
            Username = configuration["PGUSER"] ?? "postgres",
            Password = configuration["PGPASSWORD"] ?? string.Empty,
            SslMode = SslMode.Prefer
        };

        return csb.ConnectionString;
    }

    throw new InvalidOperationException(
        "No se encontró la cadena de conexión. Configura DATABASE_URL, ConnectionStrings__DefaultConnection o PGHOST/PGPORT/PGDATABASE/PGUSER/PGPASSWORD."
    );
}