using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortafolioApi.DTOs.PortfolioChat;

namespace PortafolioApi.Services;

public class GeminiChatService : IGeminiChatService
{
    public const string HttpClientName = "Gemini";
    private const string EndpointBase = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash-lite:generateContent";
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
        var apiKey = _configuration["Gemini:ApiKey"]?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("No se encontró la configuración 'Gemini:ApiKey'.");
        }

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
        var requestUrl = $"{EndpointBase}?key={Uri.EscapeDataString(apiKey)}";

        using var response = await client.PostAsJsonAsync(requestUrl, payload, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "Error al llamar a Gemini API. StatusCode: {StatusCode}. Detalle: {ErrorBody}",
                (int)response.StatusCode,
                errorBody);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new GeminiApiException(
                    "El asistente alcanzó temporalmente el límite de consultas. Intenta nuevamente en unos segundos.",
                    HttpStatusCode.TooManyRequests);
            }

            throw new GeminiApiException(
                "No fue posible obtener una respuesta del asistente en este momento.",
                HttpStatusCode.BadGateway);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var jsonDoc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var reply = ExtractReplyText(jsonDoc);
        if (string.IsNullOrWhiteSpace(reply))
        {
            return "No encontré esa información en el portafolio. Puedes comunicarte directamente mediante los datos de contacto.";
        }

        return reply;
    }

    private static string BuildSystemPrompt(string portfolioContext)
    {
        return $"""
Eres el asistente virtual del portafolio profesional descrito abajo. Responde en primera o tercera persona según corresponda, en el mismo idioma en que te escriban.
REGLAS ESTRICTAS:
1. Usa ÚNICAMENTE la información del CONTEXTO. Nunca inventes proyectos, fechas, empresas, estudios ni tecnologías.
2. Sé breve y directo: máximo 3 a 4 líneas por respuesta.
3. Si no sabes algo, si preguntan por datos que no aparecen en el contexto o fuera de tema, indícalo brevemente y proporciona los datos de contacto del perfil.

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

            // Gemini espera que el historial inicie con un turno de "user"
            while (sanitized.Count > 0 && sanitized[0].Role != "user")
            {
                sanitized.RemoveAt(0);
            }

            foreach (var item in sanitized)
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
