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

    public async Task SendTextMessageAsync(
        string toPhoneNumber,
        string message,
        CancellationToken cancellationToken = default)
    {
        var accessToken = _configuration["WhatsApp:AccessToken"]?.Trim();
        var phoneNumberId = _configuration["WhatsApp:PhoneNumberId"]?.Trim();

        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(phoneNumberId))
        {
            throw new InvalidOperationException(
                "Falta configurar 'WhatsApp:AccessToken' y/o 'WhatsApp:PhoneNumberId'.");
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

        var url = $"{GraphApiBaseUrl}/{Uri.EscapeDataString(phoneNumberId)}/messages";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var client = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            _logger.LogWarning(
                "Error al enviar mensaje de WhatsApp. StatusCode: {StatusCode}. Detalle: {ErrorBody}",
                (int)response.StatusCode,
                errorBody);

            throw new InvalidOperationException(
                $"WhatsApp Cloud API devolvió error HTTP {(int)response.StatusCode}.");
        }
    }

    public async Task NotifyNewLeadAsync(JobLead lead, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lead);

        var adminNumber = NormalizePhone(_configuration["WhatsApp:AllowedAdminNumber"]);
        if (string.IsNullOrWhiteSpace(adminNumber))
        {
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

        await SendTextMessageAsync(adminNumber, sb.ToString(), cancellationToken);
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
