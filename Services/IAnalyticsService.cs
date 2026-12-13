using PortafolioApi.DTOs.Analytics;

namespace PortafolioApi.Services;

public interface IAnalyticsService
{
    Task RegistrarChatAsync(
        string mensajeUsuario,
        string respuestaModelo,
        string? ip,
        string? userAgent,
        CancellationToken cancellationToken = default);

    Task RegistrarVisitaAsync(
        string evento,
        string? ruta,
        string? referrer,
        string? ip,
        string? userAgent,
        CancellationToken cancellationToken = default);

    Task<AnalyticsSummaryDto> GetSummaryAsync(
        int limit = 50,
        CancellationToken cancellationToken = default);
}
