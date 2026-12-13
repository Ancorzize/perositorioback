namespace PortafolioApi.Services;

public class LeadHunterBackgroundService : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RunInterval = TimeSpan.FromHours(24);
    private const int MinScoreToNotify = 6;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LeadHunterBackgroundService> _logger;

    public LeadHunterBackgroundService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<LeadHunterBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RunDailyHuntAsync(stoppingToken);

        using var timer = new PeriodicTimer(RunInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunDailyHuntAsync(stoppingToken);
        }
    }

    private async Task RunDailyHuntAsync(CancellationToken stoppingToken)
    {
        var hasGemini = !string.IsNullOrWhiteSpace(_configuration["Gemini:ApiKey"]);
        var hasWhatsApp =
            !string.IsNullOrWhiteSpace(_configuration["WhatsApp:AccessToken"]) &&
            !string.IsNullOrWhiteSpace(_configuration["WhatsApp:PhoneNumberId"]) &&
            !string.IsNullOrWhiteSpace(_configuration["WhatsApp:AllowedAdminNumber"]);

        if (!hasGemini || !hasWhatsApp)
        {
            _logger.LogInformation(
                "LeadHunterBackgroundService omitido: configura Gemini:ApiKey y WhatsApp (AccessToken, PhoneNumberId, AllowedAdminNumber) para activar el escaneo diario.");
            return;
        }

        try
        {
            _logger.LogInformation("LeadHunterBackgroundService: iniciando escaneo diario de vacantes.");

            using var scope = _scopeFactory.CreateScope();
            var analyzer = scope.ServiceProvider.GetRequiredService<ILeadAnalyzerService>();
            var whatsApp = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();

            var result = await analyzer.AnalyzeAndSaveLeadsAsync(stoppingToken);

            var leadsToNotify = result.NotifiableLeads
                .Where(l => l.MatchScore >= MinScoreToNotify)
                .ToList();

            foreach (var lead in leadsToNotify)
            {
                stoppingToken.ThrowIfCancellationRequested();
                await whatsApp.NotifyNewLeadAsync(lead, stoppingToken);
            }

            _logger.LogInformation(
                "LeadHunterBackgroundService: finalizado. Vacantes revisadas: {Scraped}, analizadas: {Analyzed}, notificadas: {Notified}.",
                result.ScrapedCount,
                result.AnalyzedCount,
                leadsToNotify.Count);
        }
        catch (OperationCanceledException)
        {
            // Apagado normal de la aplicación
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error durante la ejecución diaria de LeadHunterBackgroundService.");
        }
    }
}
