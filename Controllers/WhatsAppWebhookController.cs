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

        Console.WriteLine($"[WA-WEBHOOK-GET] mode='{mode}' | verifyTokenProvided={!string.IsNullOrWhiteSpace(verifyToken)} | expectedConfigured={!string.IsNullOrWhiteSpace(expectedToken)}");
        _logger.LogInformation("[WA-WEBHOOK-GET] Solicitud de verificación de webhook. mode={Mode}", mode);

        if (!string.Equals(mode, "subscribe", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(expectedToken) ||
            string.IsNullOrWhiteSpace(verifyToken))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!ConstantTimeEquals(expectedToken, verifyToken.Trim()))
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        return Content(challenge ?? string.Empty, "text/plain");
    }

    [HttpPost]
    public async Task<IActionResult> ReceiveWebhook(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var rawBody = await reader.ReadToEndAsync(cancellationToken);

        Console.WriteLine($"[WA-WEBHOOK-POST] RawBody recibido: {rawBody}");
        _logger.LogInformation("[WA-WEBHOOK-POST] RawBody recibido: {RawBody}", rawBody);

        var rawAllowedAdmin = _configuration["WhatsApp:AllowedAdminNumber"];
        var allowedAdminNumber = WhatsAppService.NormalizePhone(rawAllowedAdmin);

        Console.WriteLine($"[WA-WEBHOOK-POST] AllowedAdminNumber configurado: raw='{rawAllowedAdmin ?? "<VACÍO>"}' | normalizado='{allowedAdminNumber}'");
        _logger.LogInformation("[WA-WEBHOOK-POST] AllowedAdminNumber normalizado: {AllowedAdmin}", allowedAdminNumber);

        if (string.IsNullOrWhiteSpace(rawBody))
        {
            Console.WriteLine("[WA-WEBHOOK-POST] Ignorado: el cuerpo de la petición llegó vacío.");
            return Ok();
        }

        JsonDocument jsonDoc;
        try
        {
            jsonDoc = JsonDocument.Parse(rawBody);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"[WA-WEBHOOK-POST] Ignorado: JSON inválido ({ex.Message}).");
            _logger.LogWarning(ex, "[WA-WEBHOOK-POST] JSON inválido recibido en el webhook.");
            return Ok();
        }

        using (jsonDoc)
        {
            var payload = jsonDoc.RootElement;
            var hasStatuses = ContainsStatuses(payload);
            var incomingMessages = ExtractIncomingTextMessages(payload);

            if (incomingMessages.Count == 0)
            {
                if (hasStatuses)
                {
                    Console.WriteLine("[WA-WEBHOOK-POST] Ignorado: el payload es una notificación de estado (statuses: sent/delivered/read), no un mensaje entrante.");
                    _logger.LogInformation("[WA-WEBHOOK-POST] Ignorado: payload de tipo statuses.");
                }
                else
                {
                    Console.WriteLine("[WA-WEBHOOK-POST] Ignorado: el payload no contiene mensajes de tipo 'text' en entry[].changes[].value.messages[].");
                    _logger.LogInformation("[WA-WEBHOOK-POST] Ignorado: sin mensajes de texto en el payload.");
                }

                return Ok();
            }

            if (string.IsNullOrWhiteSpace(allowedAdminNumber))
            {
                Console.WriteLine("[WA-WEBHOOK-POST] Ignorado: 'WhatsApp:AllowedAdminNumber' no está configurado en el servidor.");
                _logger.LogWarning("[WA-WEBHOOK-POST] Ignorado: WhatsApp:AllowedAdminNumber no está configurado.");
                return Ok();
            }

            foreach (var msg in incomingMessages)
            {
                var sender = WhatsAppService.NormalizePhone(msg.From);

                Console.WriteLine($"[WA-WEBHOOK-POST] Mensaje extraído -> fromRaw='{msg.From}' | fromNorm='{sender}' | messageId='{msg.MessageId}' | text='{msg.Text}' | allowedAdmin='{allowedAdminNumber}'");
                _logger.LogInformation(
                    "[WA-WEBHOOK-POST] Mensaje extraído -> from={From} | messageId={MessageId} | text={Text} | allowedAdmin={AllowedAdmin}",
                    sender,
                    msg.MessageId,
                    msg.Text,
                    allowedAdminNumber);

                // Seguridad estricta: ignorar cualquier número distinto al administrador autorizado
                if (!string.Equals(sender, allowedAdminNumber, StringComparison.Ordinal))
                {
                    Console.WriteLine($"[WA-WEBHOOK-POST] Ignorado por seguridad: remitente '{sender}' NO coincide exactamente con AllowedAdminNumber '{allowedAdminNumber}'.");
                    _logger.LogWarning(
                        "[WA-WEBHOOK-POST] Ignorado: remitente {Sender} no coincide con AllowedAdminNumber {AllowedAdmin}.",
                        sender,
                        allowedAdminNumber);
                    continue;
                }

                // Deduplicación ante reintentos del webhook de Meta
                if (!string.IsNullOrWhiteSpace(msg.MessageId))
                {
                    var dedupeKey = $"wa_msg_{msg.MessageId}";
                    if (_cache.TryGetValue(dedupeKey, out _))
                    {
                        Console.WriteLine($"[WA-WEBHOOK-POST] Ignorado: mensaje duplicado ya procesado (MessageId='{msg.MessageId}').");
                        continue;
                    }

                    _cache.Set(dedupeKey, true, TimeSpan.FromMinutes(10));
                }

                try
                {
                    Console.WriteLine($"[WA-WEBHOOK-POST] Ejecutando comando '{msg.Text.Trim()}' para '{sender}'...");
                    await RouteCommandAsync(sender, msg.Text.Trim(), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Console.WriteLine($"[WA-WEBHOOK-POST] ERROR procesando comando '{msg.Text}': {ex}");
                    _logger.LogError(ex, "Error procesando comando de WhatsApp: {Text}", msg.Text);
                    await SafeReplyAsync(sender, $"⚠️ Ocurrió un error procesando el comando: {ex.Message}", cancellationToken);
                }
            }
        }

        return Ok();
    }

    [HttpPost("/api/whatsapp/test-send")]
    public async Task<IActionResult> TestSend(
        [FromQuery(Name = "token")] string? queryToken,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorizedForTestSend(queryToken))
        {
            return Unauthorized(new
            {
                message = "No autorizado. Envía el header 'X-Admin-Key' (Admin:ApiKey) o '?token=' (WhatsApp:VerifyToken)."
            });
        }

        var adminNumber = WhatsAppService.NormalizePhone(_configuration["WhatsApp:AllowedAdminNumber"]);
        if (string.IsNullOrWhiteSpace(adminNumber))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Falta configurar 'WhatsApp:AllowedAdminNumber' en Railway."
            });
        }

        try
        {
            var result = await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                "Prueba desde Railway OK",
                throwOnError: false,
                cancellationToken: cancellationToken);

            object parsedMetaResponse;
            try
            {
                parsedMetaResponse = JsonSerializer.Deserialize<JsonElement>(result.ResponseBody);
            }
            catch
            {
                parsedMetaResponse = result.ResponseBody;
            }

            return StatusCode(result.StatusCode, new
            {
                to = adminNumber,
                metaStatusCode = result.StatusCode,
                metaResponse = parsedMetaResponse
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WA-TEST-SEND] ERROR: {ex}");
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                message = ex.Message
            });
        }
    }

    private bool IsAuthorizedForTestSend(string? queryToken)
    {
        var adminKey = _configuration["Admin:ApiKey"]?.Trim();
        var providedAdminKey = Request.Headers["X-Admin-Key"].FirstOrDefault()?.Trim();

        if (!string.IsNullOrWhiteSpace(adminKey) &&
            !string.IsNullOrWhiteSpace(providedAdminKey) &&
            ConstantTimeEquals(adminKey, providedAdminKey))
        {
            return true;
        }

        var verifyToken = _configuration["WhatsApp:VerifyToken"]?.Trim();
        if (!string.IsNullOrWhiteSpace(verifyToken) &&
            !string.IsNullOrWhiteSpace(queryToken) &&
            ConstantTimeEquals(verifyToken, queryToken.Trim()))
        {
            return true;
        }

        return false;
    }

    private static bool ConstantTimeEquals(string expected, string provided)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);

        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private async Task RouteCommandAsync(string adminNumber, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var lower = text.Trim().ToLowerInvariant();

        // 1. ayuda / hola
        if (lower is "ayuda" or "hola" or "help" or "menu" or "menú")
        {
            await _whatsAppService.SendTextMessageAsync(adminNumber, BuildHelpMessage(), cancellationToken: cancellationToken);
            return;
        }

        // 2. buscar (ejecutado en segundo plano para responder 200 OK rápido a Meta)
        if (lower is "buscar" or "escanear")
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                "🔍 Buscando vacantes en Colombia y LATAM (Computrabajo, Get on Board y RSS Colombia)... Te aviso en unos segundos.",
                cancellationToken: cancellationToken);

            _ = Task.Run(() => RunManualSearchInBackgroundAsync(adminNumber));
            return;
        }

        // 3. pendientes
        if (lower is "pendientes")
        {
            await HandlePendientesAsync(adminNumber, cancellationToken);
            return;
        }

        // 4. recientes / todas
        if (lower is "recientes" or "todas")
        {
            await HandleRecientesAsync(adminNumber, cancellationToken);
            return;
        }

        // 5. diagnostico
        if (lower is "diagnostico" or "diagnóstico")
        {
            await HandleDiagnosticoAsync(adminNumber, cancellationToken);
            return;
        }

        // 6. enviar {id}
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
            cancellationToken: cancellationToken);
    }

    private async Task RunManualSearchInBackgroundAsync(string adminNumber)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var analyzer = scope.ServiceProvider.GetRequiredService<ILeadAnalyzerService>();
            var whatsApp = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();

            var result = await analyzer.AnalyzeAndSaveLeadsAsync(CancellationToken.None);

            foreach (var lead in result.NotifiableLeads)
            {
                await whatsApp.NotifyNewLeadAsync(lead, CancellationToken.None);
            }

            var summary = result.NotifiableCount > 0
                ? $"✅ Escaneo finalizado. Se analizaron *{result.AnalyzedCount}* vacantes nuevas, se guardaron *{result.SavedCount}* y se notificaron *{result.NotifiableCount}* con score ≥ 6.\nEscribe `recientes` para ver todas las guardadas o `diagnostico` para el detalle."
                : $"ℹ️ Escaneo finalizado. Se analizaron *{result.AnalyzedCount}* vacantes nuevas (*{result.SavedCount}* guardadas en BD) y ninguna alcanzó score ≥ 6.\nEscribe `recientes` para revisarlas igual o `diagnostico` para ver el desglose.";

            await whatsApp.SendTextMessageAsync(adminNumber, summary, cancellationToken: CancellationToken.None);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WA-SEARCH] ERROR en búsqueda manual: {ex}");
            _logger.LogError(ex, "Error en la búsqueda manual de LeadHunter desde WhatsApp.");
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var whatsApp = scope.ServiceProvider.GetRequiredService<IWhatsAppService>();
                await whatsApp.SendTextMessageAsync(
                    adminNumber,
                    $"⚠️ Ocurrió un error al buscar vacantes: {ex.Message}",
                    cancellationToken: CancellationToken.None);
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
                cancellationToken: cancellationToken);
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

        await _whatsAppService.SendTextMessageAsync(adminNumber, sb.ToString(), cancellationToken: cancellationToken);
    }

    private async Task HandleRecientesAsync(string adminNumber, CancellationToken cancellationToken)
    {
        var recentLeads = await _context.JobLeads
            .AsNoTracking()
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Take(6)
            .ToListAsync(cancellationToken);

        if (recentLeads.Count == 0)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                "📭 Todavía no hay vacantes guardadas en la base de datos. Escribe *buscar* para iniciar un escaneo.",
                cancellationToken: cancellationToken);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"🕒 *Últimas {recentLeads.Count} vacantes guardadas:*");
        sb.AppendLine();

        foreach (var lead in recentLeads)
        {
            var correo = string.IsNullOrWhiteSpace(lead.ContactEmail)
                ? $"Sin correo (usa: correo {lead.Id}: email)"
                : lead.ContactEmail;

            sb.AppendLine($"*#{lead.Id}* | *{lead.Title}* en *{lead.Company}*");
            sb.AppendLine($"Puntaje IA: {lead.MatchScore}/10 — {lead.Summary}");
            sb.AppendLine($"Correo: {correo}");
            sb.AppendLine($"Link: {lead.JobUrl}");
            sb.AppendLine();
        }

        await _whatsAppService.SendTextMessageAsync(adminNumber, sb.ToString().TrimEnd(), cancellationToken: cancellationToken);
    }

    private async Task HandleDiagnosticoAsync(string adminNumber, CancellationToken cancellationToken)
    {
        var totalLeads = await _context.JobLeads.AsNoTracking().CountAsync(cancellationToken);
        var pendingLeads = await _context.JobLeads.AsNoTracking().CountAsync(l => l.Status == JobLeadStatus.PendingApproval, cancellationToken);
        var sentLeads = await _context.JobLeads.AsNoTracking().CountAsync(l => l.Status == JobLeadStatus.Sent, cancellationToken);
        var ignoredLeads = await _context.JobLeads.AsNoTracking().CountAsync(l => l.Status == JobLeadStatus.Ignored, cancellationToken);

        var lastRun = _leadAnalyzerService.GetLastRunDiagnostics();

        var sb = new StringBuilder();
        sb.AppendLine("📊 *Diagnóstico LeadHunter*");
        sb.AppendLine();
        sb.AppendLine("*Base de datos:*");
        sb.AppendLine($"• Total vacantes guardadas: *{totalLeads}*");
        sb.AppendLine($"• En estado Pending: *{pendingLeads}*");
        sb.AppendLine($"• Enviadas (Sent): *{sentLeads}*");
        sb.AppendLine($"• Ignoradas (Ignored): *{ignoredLeads}*");
        sb.AppendLine();

        if (lastRun is null)
        {
            sb.Append("ℹ️ *Último escaneo:* aún no se ha ejecutado ningún escaneo desde el último reinicio. Escribe `buscar` para correr uno ahora.");
        }
        else
        {
            var ctStatusInfo = lastRun.ComputrabajoStatusCode.HasValue
                ? $"HTTP {lastRun.ComputrabajoStatusCode.Value}, detalles: {lastRun.ComputrabajoDetailsFetched}"
                : $"detalles: {lastRun.ComputrabajoDetailsFetched}";
            var fallbackNote = lastRun.RemotiveFallbackUsed ? " (fallback Remotive activo)" : string.Empty;

            sb.AppendLine($"*Último escaneo ({lastRun.ExecutedAtUtc:yyyy-MM-dd HH:mm} UTC):*");
            sb.AppendLine($"• Computrabajo CO: *{lastRun.ComputrabajoFetched}* ({ctStatusInfo})");
            sb.AppendLine($"• Get on Board: *{lastRun.GetOnBoardFetched}*");
            sb.AppendLine($"• RSS Colombia (Magneto/ElEmpleo/LinkedIn): *{lastRun.ColombiaRssFetched}*");
            sb.AppendLine($"• Otras fuentes (Remotive/Arbeitnow): *{lastRun.OtherSourcesFetched}*{fallbackNote}");
            sb.AppendLine($"• Descartadas por duplicados (lote/BD): *{lastRun.DiscardedByDuplicate}*");
            sb.AppendLine($"• Descartadas por idioma / inglés excluyente: *{lastRun.DiscardedByLanguageOrEnglish}*");
            sb.AppendLine($"• Descartadas por ubicación / stack / fecha: *{lastRun.DiscardedByLocationOrStack}*");
            sb.AppendLine($"• Analizadas por Gemini: *{lastRun.AnalyzedByGemini}*");
            sb.Append($"• Guardadas: *{lastRun.SavedCount}* (notificables score ≥ 6: *{lastRun.NotifiableCount}*)");
        }

        await _whatsAppService.SendTextMessageAsync(adminNumber, sb.ToString(), cancellationToken: cancellationToken);
    }

    private async Task HandleEnviarAsync(string adminNumber, int leadId, CancellationToken cancellationToken)
    {
        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken: cancellationToken);
            return;
        }

        if (lead.Status == JobLeadStatus.Sent)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"ℹ️ El lead *#{lead.Id}* ({lead.Company}) ya fue enviado anteriormente ({lead.SentAt:yyyy-MM-dd HH:mm} UTC).",
                cancellationToken: cancellationToken);
            return;
        }

        if (string.IsNullOrWhiteSpace(lead.ContactEmail))
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"⚠️ El lead *#{lead.Id}* ({lead.Company} - {lead.Title}) no tiene correo registrado.\n" +
                $"Asígnalo primero con:\n`correo {lead.Id}: email@dominio.com`",
                cancellationToken: cancellationToken);
            return;
        }

        await _emailSenderService.SendLeadEmailAsync(lead, cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"✅ *Correo enviado* para el lead *#{lead.Id}*\n🏢 {lead.Company} — {lead.Title}\n📧 Enviado a: {lead.ContactEmail}",
            cancellationToken: cancellationToken);
    }

    private async Task HandleIgnorarAsync(string adminNumber, int leadId, CancellationToken cancellationToken)
    {
        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken: cancellationToken);
            return;
        }

        lead.Status = JobLeadStatus.Ignored;
        await _context.SaveChangesAsync(cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"🗑️ Lead *#{lead.Id}* ({lead.Company} — {lead.Title}) marcado como *Ignorado*.",
            cancellationToken: cancellationToken);
    }

    private async Task HandleCorreoAsync(string adminNumber, int leadId, string email, CancellationToken cancellationToken)
    {
        if (!MailAddress.TryCreate(email, out var parsedEmail))
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"⚠️ El correo `{email}` no tiene un formato válido. Ejemplo: `correo {leadId}: rrhh@empresa.com`",
                cancellationToken: cancellationToken);
            return;
        }

        var lead = await _context.JobLeads.FirstOrDefaultAsync(l => l.Id == leadId, cancellationToken);
        if (lead is null)
        {
            await _whatsAppService.SendTextMessageAsync(
                adminNumber,
                $"❌ No encontré ningún lead con el ID *#{leadId}*.",
                cancellationToken: cancellationToken);
            return;
        }

        lead.ContactEmail = parsedEmail.Address;
        await _context.SaveChangesAsync(cancellationToken);

        await _whatsAppService.SendTextMessageAsync(
            adminNumber,
            $"✅ Correo del lead *#{lead.Id}* ({lead.Company}) actualizado a `{lead.ContactEmail}`.\n" +
            $"Ya está listo para enviar con: `enviar {lead.Id}`",
            cancellationToken: cancellationToken);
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
                cancellationToken: cancellationToken);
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

        await _whatsAppService.SendTextMessageAsync(adminNumber, preview, cancellationToken: cancellationToken);
    }

    private async Task SafeReplyAsync(string to, string text, CancellationToken cancellationToken)
    {
        try
        {
            await _whatsAppService.SendTextMessageAsync(to, text, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[WA-WEBHOOK-POST] No se pudo enviar respuesta de error por WhatsApp: {ex.Message}");
            _logger.LogWarning(ex, "No se pudo enviar respuesta de error por WhatsApp.");
        }
    }

    private static string BuildHelpMessage()
    {
        return """
🤖 *LeadHunter — Comandos disponibles:*

• `buscar` — Escanea nuevas vacantes en español y te notifica las de score ≥ 6.
• `pendientes` — Lista tus leads pendientes de aprobación.
• `recientes` (o `todas`) — Muestra las últimas 6 vacantes guardadas con cualquier score.
• `diagnostico` — Muestra totales en BD y el desglose del último escaneo.
• `enviar {id}` — Envía el correo del lead indicado.
• `ignorar {id}` — Descarta el lead indicado.
• `correo {id}: email@dominio.com` — Asigna o actualiza el correo de contacto.
• `editar {id}: instrucción` — Reescribe el borrador con IA según tu indicación.
• `ayuda` — Muestra este menú.
""";
    }

    private static bool ContainsStatuses(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("entry", out var entries) ||
            entries.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) ||
                changes.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var change in changes.EnumerateArray())
            {
                if (change.TryGetProperty("value", out var value) &&
                    value.TryGetProperty("statuses", out var statuses) &&
                    statuses.ValueKind == JsonValueKind.Array &&
                    statuses.GetArrayLength() > 0)
                {
                    return true;
                }
            }
        }

        return false;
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
                    {
                        Console.WriteLine($"[WA-WEBHOOK-POST] Mensaje omitido por tipo distinto a 'text': type='{type ?? "<NULL>"}'");
                        continue;
                    }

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
