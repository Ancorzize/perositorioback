using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PortafolioApi.Data;
using PortafolioApi.DTOs.LeadHunter;
using PortafolioApi.Models;

namespace PortafolioApi.Services;

public class LeadAnalyzerService : ILeadAnalyzerService
{
    public const string LastRunDiagnosticsCacheKey = "LeadHunter_LastRunDiagnostics";

    private const string ApiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/models";
    private const string DefaultModel = "gemini-3.5-flash-lite";
    private const string FallbackModel = "gemini-3.5-flash";
    private const string PortfolioUrl = "https://luisangelcordoba.com";
    private const int MaxJobsPerRun = 10;
    private const int MinScoreToNotify = 6;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly PortafolioDbContext _context;
    private readonly IJobScraperService _scraperService;
    private readonly IPortfolioContextService _portfolioContextService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LeadAnalyzerService> _logger;

    public LeadAnalyzerService(
        PortafolioDbContext context,
        IJobScraperService scraperService,
        IPortfolioContextService portfolioContextService,
        IHttpClientFactory httpClientFactory,
        IMemoryCache cache,
        IConfiguration configuration,
        ILogger<LeadAnalyzerService> logger)
    {
        _context = context;
        _scraperService = scraperService;
        _portfolioContextService = portfolioContextService;
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _configuration = configuration;
        _logger = logger;
    }

    public LeadHunterLastRunDiagnosticsDto? GetLastRunDiagnostics()
    {
        return _cache.TryGetValue(LastRunDiagnosticsCacheKey, out LeadHunterLastRunDiagnosticsDto? stats)
            ? stats
            : null;
    }

    public async Task<LeadAnalysisRunResultDto> AnalyzeAndSaveLeadsAsync(CancellationToken cancellationToken = default)
    {
        var scrapeResult = await _scraperService.ScrapeAllJobsAsync(cancellationToken);
        var scrapedJobs = scrapeResult.Jobs;

        var result = new LeadAnalysisRunResultDto
        {
            ScrapedCount =
                scrapeResult.Stats.GetOnBoardFetched +
                scrapeResult.Stats.ComputrabajoFetched +
                scrapeResult.Stats.ColombiaRssFetched +
                scrapeResult.Stats.OtherSourcesFetched,
            ScrapeStats = scrapeResult.Stats
        };

        if (scrapedJobs.Count > 0)
        {
            var candidateIds = scrapedJobs
                .Select(j => j.ExternalId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var existingIds = await _context.JobLeads
                .AsNoTracking()
                .Where(l => candidateIds.Contains(l.ExternalId))
                .Select(l => l.ExternalId)
                .ToListAsync(cancellationToken);

            var existingSet = new HashSet<string>(existingIds, StringComparer.OrdinalIgnoreCase);

            var jobsToAnalyze = scrapedJobs
                .Where(j => !existingSet.Contains(j.ExternalId))
                .Take(MaxJobsPerRun)
                .ToList();

            if (jobsToAnalyze.Count > 0)
            {
                var portfolioContext = await _portfolioContextService.GetContextAsync(cancellationToken);

                foreach (var job in jobsToAnalyze)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        var evaluation = await EvaluateJobWithGeminiAsync(portfolioContext, job, cancellationToken);
                        result.AnalyzedCount++;

                        if (evaluation is null)
                            continue;

                        var score = Math.Clamp(evaluation.Score, 1, 10);
                        var isNotifiable = score >= MinScoreToNotify;

                        var lead = new JobLead
                        {
                            ExternalId = Truncate(job.ExternalId, 200),
                            Title = Truncate(job.Title, 250),
                            Company = Truncate(job.Company, 200),
                            Source = Truncate(job.Source, 100),
                            JobUrl = Truncate(job.JobUrl, 1000),
                            ContactEmail = string.IsNullOrWhiteSpace(job.ContactEmail)
                                ? null
                                : Truncate(job.ContactEmail, 200),
                            MatchScore = score,
                            Summary = Truncate(
                                string.IsNullOrWhiteSpace(evaluation.Summary)
                                    ? $"{job.Title} en {job.Company}"
                                    : evaluation.Summary,
                                500),
                            DraftSubject = Truncate(
                                string.IsNullOrWhiteSpace(evaluation.Subject)
                                    ? $"Postulación: {job.Title} - Luis Angel Córdoba"
                                    : evaluation.Subject,
                                250),
                            DraftEmailBody = string.IsNullOrWhiteSpace(evaluation.EmailBody)
                                ? $"Hola equipo de {job.Company}, me interesa la vacante de {job.Title}. Pueden conocer mi experiencia y probar mi portafolio en {PortfolioUrl}."
                                : evaluation.EmailBody.Trim(),
                            Status = isNotifiable ? JobLeadStatus.PendingApproval : JobLeadStatus.Ignored,
                            CreatedAt = DateTime.UtcNow
                        };

                        _context.JobLeads.Add(lead);
                        await _context.SaveChangesAsync(cancellationToken);

                        existingSet.Add(lead.ExternalId);
                        result.SavedLeads.Add(lead);
                        result.SavedCount++;

                        if (isNotifiable)
                        {
                            result.NotifiableLeads.Add(lead);
                            result.NotifiableCount++;
                        }
                    }
                    catch (GeminiApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        _logger.LogWarning("Límite de tasa alcanzado en Gemini durante LeadHunter; deteniendo lote actual.");
                        break;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Error analizando la oferta '{ExternalId}' ({Title}).", job.ExternalId, job.Title);
                    }
                }
            }
        }

        var diagnostics = new LeadHunterLastRunDiagnosticsDto
        {
            ExecutedAtUtc = DateTime.UtcNow,
            GetOnBoardFetched = scrapeResult.Stats.GetOnBoardFetched,
            ComputrabajoFetched = scrapeResult.Stats.ComputrabajoFetched,
            ComputrabajoDetailsFetched = scrapeResult.Stats.ComputrabajoDetailsFetched,
            ComputrabajoStatusCode = scrapeResult.Stats.ComputrabajoStatusCode,
            RemotiveFallbackUsed = scrapeResult.Stats.RemotiveFallbackUsed,
            ColombiaRssFetched = scrapeResult.Stats.ColombiaRssFetched,
            OtherSourcesFetched = scrapeResult.Stats.OtherSourcesFetched,
            DiscardedByDuplicate = scrapeResult.Stats.DiscardedByDuplicate,
            DiscardedByLanguageOrEnglish = scrapeResult.Stats.DiscardedByLanguageOrEnglish,
            DiscardedByLocationOrStack = scrapeResult.Stats.DiscardedByLocationOrStack,
            AnalyzedByGemini = result.AnalyzedCount,
            SavedCount = result.SavedCount,
            NotifiableCount = result.NotifiableCount
        };

        _cache.Set(LastRunDiagnosticsCacheKey, diagnostics, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(7)
        });

        return result;
    }

    public async Task<JobLead> RewriteDraftAsync(
        JobLead lead,
        string instruction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lead);

        if (string.IsNullOrWhiteSpace(instruction))
            throw new ArgumentException("La instrucción de reescritura no puede estar vacía.", nameof(instruction));

        var systemInstruction =
            "Reescribe el borrador de correo de postulación siguiendo la instrucción del usuario. " +
            "Redacta SIEMPRE en español (salvo que la instrucción pida otro idioma), en primera persona, con tono cercano, profesional y directo, y máximo 90 palabras en emailBody. " +
            "Devuelve SOLO JSON válido con las claves: \"subject\" y \"emailBody\".";

        var userPrompt =
            $"ASUNTO ACTUAL: {lead.DraftSubject}\n" +
            $"CUERPO ACTUAL:\n{lead.DraftEmailBody}\n\n" +
            $"INSTRUCCIÓN: {instruction.Trim()}";

        var jsonText = await CallGeminiJsonAsync(
            systemInstruction,
            userPrompt,
            maxOutputTokens: 320,
            temperature: 0.3,
            cancellationToken);

        var rewritten = DeserializeStrict<GeminiRewriteResponse>(jsonText)
            ?? throw new InvalidOperationException("No se pudo interpretar el borrador reescrito devuelto por Gemini.");

        if (!string.IsNullOrWhiteSpace(rewritten.Subject))
            lead.DraftSubject = Truncate(rewritten.Subject, 250);

        if (!string.IsNullOrWhiteSpace(rewritten.EmailBody))
            lead.DraftEmailBody = rewritten.EmailBody.Trim();

        if (_context.Entry(lead).State == EntityState.Detached)
        {
            _context.JobLeads.Attach(lead);
        }

        _context.Entry(lead).Property(x => x.DraftSubject).IsModified = true;
        _context.Entry(lead).Property(x => x.DraftEmailBody).IsModified = true;

        await _context.SaveChangesAsync(cancellationToken);
        return lead;
    }

    private async Task<GeminiLeadEvaluationResponse?> EvaluateJobWithGeminiAsync(
        string portfolioContext,
        ScrapedJobDto job,
        CancellationToken cancellationToken)
    {
        var systemInstruction =
            "Evalúa la compatibilidad entre el PERFIL del candidato (desarrollador hispanohablante en Colombia) y la OFERTA laboral, y redacta un borrador de correo de postulación.\n" +
            "REGLAS DE PUNTUACIÓN Y REDACCIÓN:\n" +
            "1. Penaliza con score <= 4 cualquier vacante que esté exclusivamente en inglés o que exija hablar inglés fluido/bilingüe/C1/C2.\n" +
            "2. Da prioridad (score >= 6) a vacantes redactadas en español o para empresas de Colombia, LATAM o España que encajen con el stack del perfil (React, .NET, C#, JavaScript, TypeScript, Node, SQL, PostgreSQL, Full Stack, Backend, Frontend, PHP/Laravel, APIs).\n" +
            "3. Usa SOLO hechos reales del PERFIL (nunca inventes experiencia ni tecnologías).\n" +
            "4. Redacta SIEMPRE summary, subject y emailBody en ESPAÑOL profesional, cercano y directo.\n" +
            "5. Devuelve ESTRICTAMENTE JSON válido con esta estructura exacta: " +
            "{\"score\":int(1-10),\"summary\":\"resumen en 1 línea en español\",\"subject\":\"asunto corto y profesional en español\",\"emailBody\":\"texto plano en español, máximo 90 palabras, directo, en primera persona, destacando experiencia relevante del perfil y enlazando mi portafolio con chat interactivo en " + PortfolioUrl + "\"}.\n\n" +
            $"PERFIL:\n{portfolioContext}";

        var userPrompt =
            $"OFERTA:\nTítulo: {job.Title}\nEmpresa: {job.Company}\nFuente: {job.Source}\nDescripción: {job.CleanDescription}";

        var jsonText = await CallGeminiJsonAsync(
            systemInstruction,
            userPrompt,
            maxOutputTokens: 450,
            temperature: 0.25,
            cancellationToken);

        return DeserializeStrict<GeminiLeadEvaluationResponse>(jsonText);
    }

    private async Task<string> CallGeminiJsonAsync(
        string systemInstruction,
        string userPrompt,
        int maxOutputTokens,
        double temperature,
        CancellationToken cancellationToken)
    {
        var apiKey = _configuration["Gemini:ApiKey"]?.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("No se encontró la configuración 'Gemini:ApiKey'.");

        var configuredModel = _configuration["Gemini:Model"]?.Trim();
        var model = string.IsNullOrWhiteSpace(configuredModel) ? DefaultModel : configuredModel;

        var payload = new GeminiJsonRequestPayload
        {
            SystemInstruction = new GeminiContentBlock
            {
                Parts = [new GeminiTextPart { Text = systemInstruction }]
            },
            Contents =
            [
                new GeminiContentBlock
                {
                    Role = "user",
                    Parts = [new GeminiTextPart { Text = userPrompt }]
                }
            ],
            GenerationConfig = new GeminiJsonGenerationConfig
            {
                MaxOutputTokens = maxOutputTokens,
                Temperature = temperature,
                ResponseMimeType = "application/json"
            }
        };

        var client = _httpClientFactory.CreateClient(GeminiChatService.HttpClientName);

        using var response = await PostAsync(client, model, apiKey, payload, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound &&
            !string.Equals(model, FallbackModel, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "LeadHunter: modelo '{Model}' devolvió 404 en Gemini API. Reintentando con '{FallbackModel}'.",
                model,
                FallbackModel);

            using var fallbackResponse = await PostAsync(client, FallbackModel, apiKey, payload, cancellationToken);
            return await ReadGeminiResponseTextAsync(fallbackResponse, FallbackModel, cancellationToken);
        }

        return await ReadGeminiResponseTextAsync(response, model, cancellationToken);
    }

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string model,
        string apiKey,
        GeminiJsonRequestPayload payload,
        CancellationToken cancellationToken)
    {
        var url = $"{ApiBaseUrl}/{Uri.EscapeDataString(model)}:generateContent";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("x-goog-api-key", apiKey);

        return await client.SendAsync(request, cancellationToken);
    }

    private async Task<string> ReadGeminiResponseTextAsync(
        HttpResponseMessage response,
        string model,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "LeadHunter: error en Gemini API (modelo: {Model}). StatusCode: {StatusCode}. Detalle: {ErrorBody}",
                model,
                (int)response.StatusCode,
                errorBody);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new GeminiApiException(
                    "Se alcanzó temporalmente el límite de consultas en Gemini.",
                    HttpStatusCode.TooManyRequests);
            }

            throw new GeminiApiException(
                "No fue posible analizar la oferta con Gemini en este momento.",
                HttpStatusCode.BadGateway);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var firstCandidate = candidates[0];
        if (!firstCandidate.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var fragments = new List<string>();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var textProp) &&
                textProp.ValueKind == JsonValueKind.String)
            {
                var text = textProp.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    fragments.Add(text.Trim());
            }
        }

        return string.Join("\n", fragments).Trim();
    }

    private static T? DeserializeStrict<T>(string rawText) where T : class
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return null;

        var cleaned = rawText.Trim();
        if (cleaned.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = cleaned.IndexOf('\n');
            if (firstNewline >= 0)
                cleaned = cleaned[(firstNewline + 1)..];
            if (cleaned.EndsWith("```", StringComparison.Ordinal))
                cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();
        }

        return JsonSerializer.Deserialize<T>(cleaned, JsonOptions);
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private sealed class GeminiJsonRequestPayload
    {
        [JsonPropertyName("system_instruction")]
        public GeminiContentBlock SystemInstruction { get; set; } = new();

        [JsonPropertyName("contents")]
        public List<GeminiContentBlock> Contents { get; set; } = [];

        [JsonPropertyName("generationConfig")]
        public GeminiJsonGenerationConfig GenerationConfig { get; set; } = new();
    }

    private sealed class GeminiContentBlock
    {
        [JsonPropertyName("role")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Role { get; set; }

        [JsonPropertyName("parts")]
        public List<GeminiTextPart> Parts { get; set; } = [];
    }

    private sealed class GeminiTextPart
    {
        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;
    }

    private sealed class GeminiJsonGenerationConfig
    {
        [JsonPropertyName("maxOutputTokens")]
        public int MaxOutputTokens { get; set; }

        [JsonPropertyName("temperature")]
        public double Temperature { get; set; }

        [JsonPropertyName("responseMimeType")]
        public string ResponseMimeType { get; set; } = "application/json";
    }

    private sealed class GeminiLeadEvaluationResponse
    {
        public int Score { get; set; }
        public string Summary { get; set; } = string.Empty;
        public string Subject { get; set; } = string.Empty;
        public string EmailBody { get; set; } = string.Empty;
    }

    private sealed class GeminiRewriteResponse
    {
        public string Subject { get; set; } = string.Empty;
        public string EmailBody { get; set; } = string.Empty;
    }
}
