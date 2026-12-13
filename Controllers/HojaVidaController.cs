using Microsoft.AspNetCore.Mvc;
using PortafolioApi.Services;

[ApiController]
[Route("api/[controller]")]
public class HojaVidaController : ControllerBase
{
    private readonly IHojaVidaService _service;
    private readonly IPdfService _pdfService;
    private readonly IPortfolioCacheService _cache;
    private readonly IAnalyticsService _analyticsService;

    public HojaVidaController(
        IHojaVidaService service,
        IPdfService pdfService,
        IPortfolioCacheService cache,
        IAnalyticsService analyticsService)
    {
        _service = service;
        _pdfService = pdfService;
        _cache = cache;
        _analyticsService = analyticsService;
    }

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var result = await _service.GetHojaVidaAsync();
        return Ok(result);
    }

    [HttpGet("pdf")]
    public async Task<IActionResult> GetPdf(CancellationToken cancellationToken)
    {
        var pdf = await _cache.GetOrCreateAsync(PortfolioCacheKeys.HojaVidaPdf, async () =>
        {
            var data = await _service.GetHojaVidaAsync();
            return _pdfService.GenerarPdfHojaVida(data);
        });

        await _analyticsService.RegistrarVisitaAsync(
            evento: "descarga_pdf",
            ruta: "/api/HojaVida/pdf",
            referrer: Request.Headers.Referer.ToString(),
            ip: HttpContext.Connection.RemoteIpAddress?.ToString(),
            userAgent: Request.Headers.UserAgent.ToString(),
            cancellationToken: cancellationToken);

        return File(pdf, "application/pdf", "HojaVida.pdf");
    }
}