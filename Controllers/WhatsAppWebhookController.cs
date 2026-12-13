using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PortafolioApi.Data;
using PortafolioApi.Models;
using PortafolioApi.Services;

namespace PortafolioApi.Controllers;

[ApiController]
[Route("api/whatsapp/webhook")]
public class WhatsAppWebhookController : ControllerBase
{
    private static readonly Regex EnviarRegex = new(@"^enviar\s+#?(\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex IgnorarRegex = new(@"^ignorar\s+#?(\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CorreoRegex = new(@"^correo\s+#?(\d+)\s*:?\s*(\S+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EditarRegex = new(@"^editar\s+#?(\d+)\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private readonly PortafolioDbContext _context;
    private readonly IWhatsAppService _whatsAppService;
    private readonly ILeadAnalyzerService _leadAnalyzerService;
    private readonly IEmailSenderService _emailSenderService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _configuration;
    private readonly ILogger<WhatsAppWebhookController> _logger;

    public WhatsAppWebhookController(
        PortafolioDbContext context,
        IWhatsAppService whatsAppService,
        ILeadAnalyzerService leadAnalyzerService,
        IEmailSenderService emailSenderService,
        IServiceScopeFactory scopeFactory,
        IMemoryCache cache,
        IConfiguration configuration,
        ILogger<WhatsAppWebhookController> logger)
    {
        _context = context;
        _whatsAppService = whatsAppService;
        _leadAnalyzerService = leadAnalyzerService;
        _emailSenderService = emailSenderService;
        _scopeFactory = scopeFactory;
        _cache = cache;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult VerifyWebhook(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken,
        [FromQuery(Name = "hub.challenge")] string? challenge)
    {
        var expectedToken = _configuration["WhatsApp:VerifyToken"]?.Trim();

        if (!string.Equals(mode, "subscribe", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(expectedToken) ||
            string.IsNullOrWhiteSpace(verifyToken))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var providedBytes = Encoding.UTF8.GetBytes(verifyToken.Trim());

        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        return Content(challenge ?? string.Empty, "text/plain");
    }

    [HttpPost]
    public async Task<IActionResult> ReceiveWebhook(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken)
    {
        var allowedAdminNumber = WhatsAppService.NormalizePhone(_configuration["WhatsApp:AllowedAdminNumber"]);
        if (string.IsNullOrWhiteSpace(allowedAdminNumber))
        {
            return Ok();
        }

        var incomingMessages = ExtractIncomingTextMessages(payload);
        if (incomingMessages.Count == 0)
        {
            return Ok();
        }

        foreach (var msg in incomingMessages)
        {
            // Seguridad estricta: ignorar cualquier número distinto al administrador autorizado
            var sender = WhatsAppService.NormalizePhone(msg.From);
            if (!string.Equals(sender, allowedAdminNumber, StringComparison.Ordinal))
            {
                continue;
            }

            // Deduplicación ante reintentos del webhook de Meta
            if (!string.IsNullOrWhiteSpace(msg.MessageId))
            {
                var dedupeKey = $"wa_msg_{msg.MessageId}";
                if (_cache.TryGetValue(dedupeKey, out _))
                    continue;

                _cache.Set(dedupeKey, true, TimeSpan.FromMinutes(10));
            }

            try
            {
                await RouteCommandAsync(sender, msg.Text.Trim(), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error procesando comando de WhatsApp: {Text}", msg.Text);
                await SafeReplyAsync(sender, $"⚠️ Ocurrió un error procesando el comando: {ex.Message}", cancellationToken);
            }
        }

        return Ok();
    }

    private async Task RouteCommandAsync(string adminNumber, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var lower = text.Trim().ToLowerInvariant();

        // 1. ayuda / hola
        if (lower is "ayuda" or "hola" or "help" or "menu" or "menú")
        {
            await _whatsAppService.SendTextMessageAsync(adminNumber, BuildHelpMessage(), cancellationToken);
            return;
        }

        // 2. buscar (ejecutado en segundo plano para responder 200 OK rápido a Meta)
        if (lower is "buscar" or "escanear")
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                "🔍 Buscando vacantes nuevas en Remotive y Arbeitnow... Te aviso en unos segundos.",
                cancellationToken);

            _ = Task.Run(() => RunManualSearchInBackgroundAsync(adminNumber));
            return;
        }

        // 3. pendientes
        if (lower is "pendientes")
        {
            await HandlePendientesAsync(adminNumber, cancellationToken);
            return;
        }

        // 4. enviar {id}
        var enviarMatch = EnviarRegex.Match(text);
        if (enviarMatch.Success && int.TryParse(enviarMatch.Groups[1].Value, out var enviarId))
        {
            await HandleEnviarAsync(adminNumber, enviarId, cancellationToken);
            return;
        }

        // 5. ignorar {id}
        var ignorarMatch = IgnorarRegex.Match(text);
        if (ignorarMatch.Success && int.TryParse(ignorarMatch.Groups[1].Value, out var ignorarId))
        {
            await HandleIgnorarAsync(adminNumber, ignorarId, cancellationToken);
            return;
        }

        // 6. correo {id}: {email}
        var correoMatch = CorreoRegex.Match(text);
        if (correoMatch.Success && int.TryParse(correoMatch.Groups[1].Value, out var correoId))
        {
            var email = correoMatch.Groups[2].Value.Trim();
            await HandleCorreoAsync(adminNumber, correoId, email, cancellationToken);
            return;
        }

        // 7. editar {id}: {instruccion}
        var editarMatch = EditarRegex.Match(text);
        if (editarMatch.Success && int.TryParse(editarMatch.Groups[1].Value, out var editarId))
        {
            var instruction = editarMatch.Groups[2].Value.Trim();
            await HandleEditarAsync(adminNumber, editarId, instruction, cancellationToken);
            return;
        }

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            "❓ Comando no reconocido. Escribe *ayuda* para ver los comandos disponibles.",
            cancellationToken);
    }

    private async Task RunManualSearchInBackgroundAsync(string adminNumber)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var analyzer = scope.ServiceProvider.GetRequiredService<ILeadAnalyzerService>();
            var whatsApp = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();

            var result = await analyzer.AnalyzeAndSaveLeadsAsync(CancellationToken.None);

            foreach (var lead in result.SavedLeads)
            {
                await whatsApp.NotifyNewLeadAsync(lead, CancellationToken.None);
            }

            var summary = result.SavedCount > 0
                ? $"✅ Escaneo finalizado. Se analizaron *{result.AnalyzedCount}* ofertas nuevas y se encontraron *{result.SavedCount}* leads con score ≥ 7."
                : $"ℹ️ Escaneo finalizado. Se revisaron *{result.ScrapedCount}* vacantes (*{result.AnalyzedCount}* nuevas analizadas) y no hubo nuevos leads con score ≥ 7.";

            await whatsApp.SendTextMessageAsync(adminNumber, summary, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error en la búsqueda manual de LeadHunter desde WhatsApp.");
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var whatsApp = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();
                await whatsApp.SendTextMessageAsync(
                    adminNumber,
                    $"⚠️ Ocurrió un error al buscar vacantes: {ex.Message}",
                    CancellationToken.None);
            }
            catch
            {
                // Ignorar fallo secundario de notificación
            }
        }
    }

    private async Task HandlePendientesAsync(string adminNumber, CancellationToken cancellationToken)
    {
        var pendingLeads = await _context.JobLeads
            .AsNoTracking()
            .Where(l => l.Status == JobLeadStatus.PendingApproval)
            .OrderByDescending(l => l.MatchScore)
            .ThenByDescending(l => l.CreatedAt)
            .Take(15)
            .ToListAsync(cancellationToken);

        if (pendingLeads.Count == 0)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                "📭 No tienes leads pendientes de aprobación. Escribe *buscar* para escanear nuevas vacantes.",
                cancellationToken);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"📋 *Leads pendientes ({pendingLeads.Count}):*");
        sb.AppendLine();

        foreach (var lead in pendingLeads)
        {
            var correo = string.IsNullOrWhiteSpace(lead.ContactEmail)
                ? "⚠️ Sin correo"
                : lead.ContactEmail;

            sb.AppendLine($"• *#{lead.Id}* | Score *{lead.MatchScore}/10* | {lead.Company} — {lead.Title}");
            sb.AppendLine($"  📧 {correo}");
        }

        sb.AppendLine();
        sb.Append("Usa `enviar {id}`, `ignorar {id}`, `correo {id}: email` o `editar {id}: instrucción`.");

        await _whatsAppService.SendTextMessageAsync(adminNumber, sb.ToString(), cancellationToken);
    }

    private async Task HandleEnviarAsync(string adminNumber, int leadId, CancellationToken cancellationToken)
    {
        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken);
            return;
        }

        if (lead.Status == JobLeadStatus.Sent)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"ℹ️ El lead *#{lead.Id}* ({lead.Company}) ya fue enviado anteriormente ({lead.SentAt:yyyy-MM-dd HH:mm} UTC).",
                cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(lead.ContactEmail))
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"⚠️ El lead *#{lead.Id}* ({lead.Company} - {lead.Title}) no tiene correo registrado.\n" +
                $"Asígnalo primero con:\n`correo {lead.Id}: email@dominio.com`",
                cancellationToken);
            return;
        }

        await _emailSenderService.SendLeadEmailAsync(lead, cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"✅ *Correo enviado* para el lead *#{lead.Id}*\n🏢 {lead.Company} — {lead.Title}\n📧 Enviado a: {lead.ContactEmail}",
            cancellationToken);
    }

    private async Task HandleIgnorarAsync(string adminNumber, int leadId, CancellationToken cancellationToken)
    {
        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken);
            return;
        }

        lead.Status = JobLeadStatus.Ignored;
        await _context.SaveChangesAsync(cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"🗑️ Lead *#{lead.Id}* ({lead.Company} — {lead.Title}) marcado como *Ignorado*.",
            cancellationToken);
    }

    private async Task HandleCorreoAsync(string adminNumber, int leadId, string email, CancellationToken cancellationToken)
    {
        if (!MailAddress.TryCreate(email, out var parsedEmail))
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"⚠️ El correo `{email}` no tiene un formato válido. Ejemplo: `correo {leadId}: rrhh@empresa.com`",
                cancellationToken);
            return;
        }

        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken);
            return;
        }

        lead.ContactEmail = parsedEmail.Address;
        await _context.SaveChangesAsync(cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"✅ Correo del lead *#{lead.Id}* ({lead.Company}) actualizado a `{lead.ContactEmail}`.\n" +
            $"Ya está listo para enviar con: `enviar {lead.Id}`",
            cancellationToken);
    }

    private async Task HandleEditarAsync(
        string adminNumber,
        int leadId,
        string instruction,
        CancellationToken cancellationToken)
    {
        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken);
            return;
        }

        var updatedLead = await _leadAnalyzerService.RewriteDraftAsync(lead, instruction, cancellationToken);

        var correoTexto = string.IsNullOrWhiteSpace(updatedLead.ContactEmail)
            ? "⚠️ Sin correo detectado"
            : updatedLead.ContactEmail;

        var preview =
            $"✏️ *Borrador actualizado — Lead #{updatedLead.Id}*\n" +
            $"🏢 {updatedLead.Company} — {updatedLead.Title}\n" +
            $"📧 *Correo:* {correoTexto}\n\n" +
            $"✉️ *Asunto:* {updatedLead.DraftSubject}\n" +
            $"*Borrador:*\n{updatedLead.DraftEmailBody}\n\n" +
            $"Confirma con `enviar {updatedLead.Id}`, vuelve a ajustar con `editar {updatedLead.Id}: ...` o descarta con `ignorar {updatedLead.Id}`.";

        await _whatsAppService.SendTextMessageAsync(adminNumber, preview, cancellationToken);
    }

    private async Task SafeReplyAsync(string to, string text, CancellationToken cancellationToken)
    {
        try
        {
            await _whatsAppService.SendTextMessageAsync(to, text, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo enviar respuesta de error por WhatsApp.");
        }
    }

    private static string BuildHelpMessage()
    {
        return """
🤖 *LeadHunter — Comandos disponibles:*

• `buscar` — Escanea nuevas vacantes y te notifica las mejores (score ≥ 7).
• `pendientes` — Lista tus leads pendientes de aprobación.
• `enviar {id}` — Envía el correo del lead indicado.
• `ignorar {id}` — Descarta el lead indicado.
• `correo {id}: email@dominio.com` — Asigna o actualiza el correo de contacto.
• `editar {id}: instrucción` — Reescribe el borrador con IA según tu indicación.
• `ayuda` — Muestra este menú.
""";
    }

    private static List<IncomingWhatsAppMessage> ExtractIncomingTextMessages(JsonElement payload)
    {
        var list = new List<IncomingWhatsAppMessage>();

        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("entry", out var entries) ||
            entries.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) ||
                changes.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var change in changes.EnumerateArray())
            {
                if (!change.TryGetProperty("value", out var value) ||
                    !value.TryGetProperty("messages", out var messages) ||
                    messages.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var message in messages.EnumerateArray())
                {
                    var type = message.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                        ? typeProp.GetString()
                        : null;

                    if (!string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var from = message.TryGetProperty("from", out var fromProp) && fromProp.ValueKind == JsonValueKind.String
                        ? fromProp.GetString()
                        : null;

                    var id = message.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                        ? idProp.GetString()
                        : null;

                    string? body = null;
                    if (message.TryGetProperty("text", out var textObj) &&
                        textObj.TryGetProperty("body", out var bodyProp) &&
                        bodyProp.ValueKind == JsonValueKind.String)
                    {
                        body = bodyProp.GetString();
                    }

                    if (!string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(body))
                    {
                        list.Add(new IncomingWhatsAppMessage(from, id, body));
                    }
                }
            }
        }

        return list;
    }

    private sealed record IncomingWhatsAppMessage(string From, string? MessageId, string Text);
}
