using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using PortafolioApi.Models;

namespace PortafolioApi.Services;

public class WhatsAppService : IWhatsAppService
{
    public const string HttpClientName = "WhatsApp";
    private const string GraphApiBaseUrl = "https://graph.facebook.com/v21.0";
    private const int MaxWhatsAppMessageLength = 4000;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<WhatsAppService> _logger;

    public WhatsAppService(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<WhatsAppService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<WhatsAppSendResult> SendTextMessageAsync(
        string toPhoneNumber,
        string message,
        bool throwOnError = true,
        CancellationToken cancellationToken = default)
    {
        var accessToken = _configuration["WhatsApp:AccessToken"]?.Trim();
        var phoneNumberId = _configuration["WhatsApp:PhoneNumberId"]?.Trim();

        var tokenPreview = string.IsNullOrEmpty(accessToken)
            ? "<VACÍO/NULL>"
            : accessToken.Length <= 10
                ? $"{accessToken} (len={accessToken.Length})"
                : $"{accessToken[..10]}... (len={accessToken.Length})";

        var url = $"{GraphApiBaseUrl}/{Uri.EscapeDataString(phoneNumberId ?? string.Empty)}/messages";

        Console.WriteLine($"[WA-SEND] URL: {url} | PhoneNumberId: '{phoneNumberId ?? "<VACÍO>"}' | TokenPreview: {tokenPreview} | To: '{toPhoneNumber}'");
        _logger.LogInformation(
            "[WA-SEND] URL: {Url} | PhoneNumberId: {PhoneNumberId} | TokenPreview: {TokenPreview} | To: {To}",
            url,
            phoneNumberId ?? "<VACÍO>",
            tokenPreview,
            toPhoneNumber);

        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(phoneNumberId))
        {
            const string missingMsg = "Falta configurar 'WhatsApp:AccessToken' y/o 'WhatsApp:PhoneNumberId'.";
            Console.WriteLine($"[WA-SEND] ERROR CONFIG: {missingMsg}");
            throw new InvalidOperationException(missingMsg);
        }

        var normalizedTo = NormalizePhone(toPhoneNumber);
        if (string.IsNullOrWhiteSpace(normalizedTo))
        {
            throw new ArgumentException("El número de teléfono destino no puede estar vacío.", nameof(toPhoneNumber));
        }

        var body = string.IsNullOrWhiteSpace(message) ? " " : message.Trim();
        if (body.Length > MaxWhatsAppMessageLength)
        {
            body = body[..(MaxWhatsAppMessageLength - 3)] + "...";
        }

        var payload = new WhatsAppTextRequestPayload
        {
            MessagingProduct = "whatsapp",
            RecipientType = "individual",
            To = normalizedTo,
            Type = "text",
            Text = new WhatsAppTextBody
            {
                PreviewUrl = false,
                Body = body
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        var statusCode = (int)response.StatusCode;

        Console.WriteLine($"[WA-SEND] Meta StatusCode: {statusCode} | ResponseBody: {responseBody}");
        _logger.LogInformation(
            "[WA-SEND] Meta StatusCode: {StatusCode} | ResponseBody: {ResponseBody}",
            statusCode,
            responseBody);

        var result = new WhatsAppSendResult(statusCode, responseBody, response.IsSuccessStatusCode);

        if (!response.IsSuccessStatusCode && throwOnError)
        {
            throw new InvalidOperationException(
                $"WhatsApp Cloud API devolvió error HTTP {statusCode}: {responseBody}");
        }

        return result;
    }

    public async Task NotifyNewLeadAsync(JobLead lead, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lead);

        var adminNumber = NormalizePhone(_configuration["WhatsApp:AllowedAdminNumber"]);
        if (string.IsNullOrWhiteSpace(adminNumber))
        {
            Console.WriteLine($"[WA-NOTIFY] Omitido para lead #{lead.Id}: 'WhatsApp:AllowedAdminNumber' está vacío.");
            _logger.LogWarning("No se notificó el lead {LeadId} porque 'WhatsApp:AllowedAdminNumber' no está configurado.", lead.Id);
            return;
        }

        var correoTexto = string.IsNullOrWhiteSpace(lead.ContactEmail)
            ? "⚠️ Sin correo detectado"
            : lead.ContactEmail.Trim();

        var sb = new StringBuilder();
        sb.AppendLine($"🎯 *Nuevo Lead #{lead.Id}* — Score: *{lead.MatchScore}/10*");
        sb.AppendLine($"🏢 *Empresa:* {lead.Company}");
        sb.AppendLine($"💼 *Puesto:* {lead.Title}");
        sb.AppendLine($"📧 *Correo:* {correoTexto}");
        sb.AppendLine($"🔗 *Vacante:* {lead.JobUrl}");

        if (!string.IsNullOrWhiteSpace(lead.Summary))
        {
            sb.AppendLine($"📝 *Resumen:* {lead.Summary}");
        }

        sb.AppendLine();
        sb.AppendLine($"✉️ *Asunto:* {lead.DraftSubject}");
        sb.AppendLine("*Borrador:*");
        sb.AppendLine(lead.DraftEmailBody);
        sb.AppendLine();
        sb.AppendLine("⚡ *Comandos rápidos:*");
        sb.AppendLine($"• `enviar {lead.Id}`");
        sb.AppendLine($"• `ignorar {lead.Id}`");
        sb.AppendLine($"• `editar {lead.Id}: hazlo más corto`");
        sb.Append($"• `correo {lead.Id}: rrhh@empresa.com`");

        await SendTextMessageAsync(adminNumber, sb.ToString(), cancellationToken: cancellationToken);
    }

    public static string NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
            return string.Empty;

        var digits = new StringBuilder(phone.Length);
        foreach (var ch in phone)
        {
            if (char.IsDigit(ch))
                digits.Append(ch);
        }

        return digits.ToString();
    }

    private sealed class WhatsAppTextRequestPayload
    {
        [JsonPropertyName("messaging_product")]
        public string MessagingProduct { get; set; } = "whatsapp";

        [JsonPropertyName("recipient_type")]
        public string RecipientType { get; set; } = "individual";

        [JsonPropertyName("to")]
        public string To { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = "text";

        [JsonPropertyName("text")]
        public WhatsAppTextBody Text { get; set; } = new();
    }

    private sealed class WhatsAppTextBody
    {
        [JsonPropertyName("preview_url")]
        public bool PreviewUrl { get; set; }

        [JsonPropertyName("body")]
        public string Body { get; set; } = string.Empty;
    }
}
