using Microsoft.EntityFrameworkCore;
using PortafolioApi.Data;
using PortafolioApi.DTOs.Analytics;
using PortafolioApi.Models;

namespace PortafolioApi.Services;

public class AnalyticsService : IAnalyticsService
{
    private readonly PortafolioDbContext _context;
    private readonly ILogger<AnalyticsService> _logger;

    public AnalyticsService(PortafolioDbContext context, ILogger<AnalyticsService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task RegistrarChatAsync(
        string mensajeUsuario,
        string respuestaModelo,
        string? ip,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var entry = new ChatLog
            {
                MensajeUsuario = Truncate(mensajeUsuario, 300) ?? string.Empty,
                RespuestaModelo = respuestaModelo.Trim(),
                Ip = Truncate(ip, 64),
                UserAgent = Truncate(userAgent, 500),
                CreatedAt = DateTime.UtcNow
            };

            _context.ChatLogs.Add(entry);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Nunca romper el flujo del chatbot si la tabla aun no fue creada o hay un error transitorio
            _logger.LogWarning(ex, "No se pudo guardar el registro en chat_logs.");
        }
    }

    public async Task RegistrarVisitaAsync(
        string evento,
        string? ruta,
        string? referrer,
        string? ip,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var normalizedEvent = string.IsNullOrWhiteSpace(evento) ? "home" : evento.Trim().ToLowerInvariant();

            var entry = new VisitaPortafolio
            {
                Evento = Truncate(normalizedEvent, 50) ?? "home",
                Ruta = Truncate(ruta, 200),
                Referrer = Truncate(referrer, 500),
                Ip = Truncate(ip, 64),
                UserAgent = Truncate(userAgent, 500),
                CreatedAt = DateTime.UtcNow
            };

            _context.VisitasPortafolio.Add(entry);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo guardar el registro en visitas_portafolio.");
        }
    }

    public async Task<AnalyticsSummaryDto> GetSummaryAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var safeLimit = Math.Clamp(limit, 1, 200);
        var hace7Dias = DateTime.UtcNow.AddDays(-7);

        var totalVisitas = await _context.VisitasPortafolio
            .AsNoTracking()
            .LongCountAsync(v => v.Evento != "descarga_pdf", cancellationToken);

        var visitasUltimos7Dias = await _context.VisitasPortafolio
            .AsNoTracking()
            .LongCountAsync(v => v.Evento != "descarga_pdf" && v.CreatedAt >= hace7Dias, cancellationToken);

        var totalDescargasPdf = await _context.VisitasPortafolio
            .AsNoTracking()
            .LongCountAsync(v => v.Evento == "descarga_pdf", cancellationToken);

        var totalConsultasChat = await _context.ChatLogs
            .AsNoTracking()
            .LongCountAsync(cancellationToken);

        var consultasChatUltimos7Dias = await _context.ChatLogs
            .AsNoTracking()
            .LongCountAsync(c => c.CreatedAt >= hace7Dias, cancellationToken);

        var topReferrers = await _context.VisitasPortafolio
            .AsNoTracking()
            .Where(v => v.Evento != "descarga_pdf")
            .GroupBy(v => v.Referrer ?? "Directo")
            .Select(g => new ReferrerStatDto
            {
                Origen = g.Key,
                Total = g.Count()
            })
            .OrderByDescending(x => x.Total)
            .Take(10)
            .ToListAsync(cancellationToken);

        var ultimasConsultas = await _context.ChatLogs
            .AsNoTracking()
            .OrderByDescending(c => c.CreatedAt)
            .Take(safeLimit)
            .Select(c => new ChatLogItemDto
            {
                Id = c.Id,
                MensajeUsuario = c.MensajeUsuario,
                RespuestaModelo = c.RespuestaModelo,
                Ip = c.Ip,
                CreatedAt = c.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var ultimasVisitas = await _context.VisitasPortafolio
            .AsNoTracking()
            .OrderByDescending(v => v.CreatedAt)
            .Take(30)
            .Select(v => new VisitaItemDto
            {
                Id = v.Id,
                Evento = v.Evento,
                Ruta = v.Ruta,
                Referrer = v.Referrer,
                Ip = v.Ip,
                UserAgent = v.UserAgent,
                CreatedAt = v.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return new AnalyticsSummaryDto
        {
            TotalVisitas = totalVisitas,
            VisitasUltimos7Dias = visitasUltimos7Dias,
            TotalDescargasPdf = totalDescargasPdf,
            TotalConsultasChat = totalConsultasChat,
            ConsultasChatUltimos7Dias = consultasChatUltimos7Dias,
            TopReferrers = topReferrers,
            UltimasConsultasChat = ultimasConsultas,
            UltimasVisitas = ultimasVisitas
        };
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
