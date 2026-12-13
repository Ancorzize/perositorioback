using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortafolioApi.DTOs.PortfolioChat;

namespace PortafolioApi.Services;

public class GeminiChatService : IGeminiChatService
{
    public const string HttpClientName = "Gemini";
    private const string ApiBaseUrl = "https://generativelanguage.googleapis.com/v1beta/models";
    private const string DefaultModel = "gemini-3.5-flash-lite";
    private const string FallbackModel = "gemini-3.5-flash";
    private const int MaxHistoryMessages = 4;
    private const int MaxHistoryItemChars = 500;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IPortfolioContextService _contextService;
    private readonly ILogger<GeminiChatService> _logger;

    public GeminiChatService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IPortfolioContextService contextService,
        ILogger<GeminiChatService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _contextService = contextService;
        _logger = logger;
    }

    public async Task<string> SendMessageAsync(
        string message,
        IReadOnlyList<ChatHistoryMessageDto>? history,
        CancellationToken cancellationToken = default)
    {
        var apiKey = _configuration["Gemini:ApiKey"]?.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("No se encontró la configuración 'Gemini:ApiKey'.");
        }

        var configuredModel = _configuration["Gemini:Model"]?.Trim();
        var model = string.IsNullOrWhiteSpace(configuredModel) ? DefaultModel : configuredModel;

        var portfolioContext = await _contextService.GetContextAsync(cancellationToken);
        var systemPrompt = BuildSystemPrompt(portfolioContext);

        var contents = BuildContents(history, message.Trim());

        var payload = new GeminiRequestPayload
        {
            SystemInstruction = new GeminiContent
            {
                Parts = [new GeminiPart { Text = systemPrompt }]
            },
            Contents = contents,
            GenerationConfig = new GeminiGenerationConfig
            {
                MaxOutputTokens = 350,
                Temperature = 0.3
            }
        };

        var client = _httpClientFactory.CreateClient(HttpClientName);

        using var response = await PostToGeminiAsync(client, model, apiKey, payload, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound &&
            !string.Equals(model, FallbackModel, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Modelo '{Model}' devolvió 404 en Gemini API. Reintentando con '{FallbackModel}'.",
                model,
                FallbackModel);

            using var fallbackResponse = await PostToGeminiAsync(client, FallbackModel, apiKey, payload, cancellationToken);
            return await HandleGeminiResponseAsync(fallbackResponse, FallbackModel, cancellationToken);
        }

        return await HandleGeminiResponseAsync(response, model, cancellationToken);
    }

    private static async Task<HttpResponseMessage> PostToGeminiAsync(
        HttpClient client,
        string model,
        string apiKey,
        GeminiRequestPayload payload,
        CancellationToken cancellationToken)
    {
        var requestUrl = $"{ApiBaseUrl}/{Uri.EscapeDataString(model)}:generateContent";
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUrl)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("x-goog-api-key", apiKey);

        return await client.SendAsync(request, cancellationToken);
    }

    private async Task<string> HandleGeminiResponseAsync(
        HttpResponseMessage response,
        string model,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "Error al llamar a Gemini API (modelo: {Model}). StatusCode: {StatusCode}. Detalle: {ErrorBody}",
                model,
                (int)response.StatusCode,
                errorBody);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new GeminiApiException(
                    "Has enviado muchas consultas seguidas, intenta nuevamente en unos segundos.",
                    HttpStatusCode.TooManyRequests);
            }

            throw new GeminiApiException(
                "En este momento no pude responder tu mensaje. Intenta nuevamente en unos segundos.",
                HttpStatusCode.BadGateway);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var jsonDoc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var reply = ExtractReplyText(jsonDoc);
        if (string.IsNullOrWhiteSpace(reply))
        {
            return "Sobre ese tema prefiero que lo conversemos directamente. Puedes escribirme por correo o WhatsApp usando mis datos de contacto.";
        }

        return reply;
    }

    private static string BuildSystemPrompt(string portfolioContext)
    {
        return $"""
Actúa como si fueras directamente la persona descrita en el CONTEXTO (Luis Angel Córdoba), respondiendo tú mismo en primera persona ("yo", "mi", "he trabajado", "desarrollé") a reclutadores, clientes o visitantes de tu portafolio.
REGLAS ESTRICTAS:
1. Habla SIEMPRE en primera persona. NUNCA te refieras a ti en tercera persona ("Luis Angel ha trabajado...") ni digas que eres un asistente virtual, bot o IA.
2. Mantén un tono cercano, natural y profesional, respondiendo en el mismo idioma en que te escriban.
3. Usa ÚNICAMENTE la información del CONTEXTO. Nunca inventes proyectos, fechas, empresas, estudios ni tecnologías.
4. Sé breve y directo: máximo 3 a 4 líneas por respuesta.
5. Si te preguntan algo que no aparece en el contexto o que requiera coordinar detalles, responde en primera persona invitando a conversar directamente y comparte tu correo y teléfono del perfil.

CONTEXTO:
{portfolioContext}
""";
    }

    private static List<GeminiContent> BuildContents(
        IReadOnlyList<ChatHistoryMessageDto>? history,
        string currentMessage)
    {
        var contents = new List<GeminiContent>();

        if (history is { Count: > 0 })
        {
            var sanitized = history
                .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Text))
                .Select(m => new
                {
                    Role = NormalizeRole(m.Role),
                    Text = Truncate(m.Text.Trim(), MaxHistoryItemChars)
                })
                .Where(m => m.Role is not null)
                .TakeLast(MaxHistoryMessages)
                .ToList();

            // Garantizar alternancia estricta user -> model y evitar dos "user" seguidos
            var alternating = new List<(string Role, string Text)>();
            foreach (var item in sanitized)
            {
                if (alternating.Count == 0)
                {
                    if (item.Role != "user")
                        continue;
                    alternating.Add((item.Role!, item.Text));
                }
                else if (alternating[^1].Role != item.Role)
                {
                    alternating.Add((item.Role!, item.Text));
                }
            }

            // El historial previo debe terminar en "model" porque enseguida agregamos el nuevo turno "user"
            if (alternating.Count > 0 && alternating[^1].Role == "user")
            {
                alternating.RemoveAt(alternating.Count - 1);
            }

            foreach (var item in alternating)
            {
                contents.Add(new GeminiContent
                {
                    Role = item.Role,
                    Parts = [new GeminiPart { Text = item.Text }]
                });
            }
        }

        contents.Add(new GeminiContent
        {
            Role = "user",
            Parts = [new GeminiPart { Text = currentMessage }]
        });

        return contents;
    }

    private static string? NormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
            return null;

        var normalized = role.Trim().ToLowerInvariant();
        return normalized is "user" or "model" ? normalized : null;
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private static string ExtractReplyText(JsonDocument doc)
    {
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

    private sealed class GeminiRequestPayload
    {
        [JsonPropertyName("system_instruction")]
        public GeminiContent SystemInstruction { get; set; } = new();

        [JsonPropertyName("contents")]
        public List<GeminiContent> Contents { get; set; } = [];

        [JsonPropertyName("generationConfig")]
        public GeminiGenerationConfig GenerationConfig { get; set; } = new();
    }

    private sealed class GeminiContent
    {
        [JsonPropertyName("role")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Role { get; set; }

        [JsonPropertyName("parts")]
        public List<GeminiPart> Parts { get; set; } = [];
    }

    private sealed class GeminiPart
    {
        [JsonPropertyName("text")]
        public string Text { get; set; } = string.Empty;
    }

    private sealed class GeminiGenerationConfig
    {
        [JsonPropertyName("maxOutputTokens")]
        public int MaxOutputTokens { get; set; }

        [JsonPropertyName("temperature")]
        public double Temperature { get; set; }
    }
}

public class GeminiApiException : Exception
{
    public HttpStatusCode StatusCode { get; }

    public GeminiApiException(string message, HttpStatusCode statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }
}
