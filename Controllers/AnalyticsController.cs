using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PortafolioApi.DTOs.Analytics;
using PortafolioApi.Services;

namespace PortafolioApi.Controllers;

[ApiController]
[Route("api/analytics")]
public class AnalyticsController : ControllerBase
{
    public const string VisitRateLimitPolicyName = "AnalyticsVisitPolicy";

    private readonly IAnalyticsService _analyticsService;
    private readonly IPortfolioCacheService _cacheService;
    private readonly IConfiguration _configuration;

    public AnalyticsController(
        IAnalyticsService analyticsService,
        IPortfolioCacheService cacheService,
        IConfiguration configuration)
    {
        _analyticsService = analyticsService;
        _cacheService = cacheService;
        _configuration = configuration;
    }

    [HttpPost("visit")]
    [EnableRateLimiting(VisitRateLimitPolicyName)]
    public async Task<IActionResult> RegisterVisit(
        [FromBody] VisitaCreateDto? dto,
        CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = Request.Headers.UserAgent.ToString();

        await _analyticsService.RegistrarVisitaAsync(
            evento: dto?.Evento ?? "home",
            ruta: dto?.Ruta,
            referrer: dto?.Referrer,
            ip: ip,
            userAgent: userAgent,
            cancellationToken: cancellationToken);

        return NoContent();
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var authError = ValidateAdminKey();
        if (authError is not null)
            return authError;

        var summary = await _analyticsService.GetSummaryAsync(limit, cancellationToken);
        return Ok(summary);
    }

    [HttpPost("clear-cache")]
    public IActionResult ClearCache()
    {
        var authError = ValidateAdminKey();
        if (authError is not null)
            return authError;

        _cacheService.InvalidateAll();
        return Ok(new { message = "Caché del portafolio limpiada correctamente." });
    }

    private IActionResult? ValidateAdminKey()
    {
        var configuredKey = _configuration["Admin:ApiKey"]?.Trim();
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Configura la variable Admin__ApiKey en Railway para acceder a este endpoint."
            });
        }

        var providedKey = Request.Headers["X-Admin-Key"].FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(providedKey))
        {
            return Unauthorized(new { message = "Falta el header X-Admin-Key." });
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
        var providedBytes = Encoding.UTF8.GetBytes(providedKey);

        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            return Unauthorized(new { message = "Clave de administrador inválida." });
        }

        return null;
    }
}
