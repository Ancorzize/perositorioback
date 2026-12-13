using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PortafolioApi.DTOs.PortfolioChat;
using PortafolioApi.Services;

namespace PortafolioApi.Controllers;

[ApiController]
[Route("api/portfolio-chat")]
public class PortfolioChatController : ControllerBase
{
    public const string RateLimitPolicyName = "PortfolioChatPolicy";

    private readonly IGeminiChatService _geminiChatService;
    private readonly IAnalyticsService _analyticsService;
    private readonly ILogger<PortfolioChatController> _logger;

    public PortfolioChatController(
        IGeminiChatService geminiChatService,
        IAnalyticsService analyticsService,
        ILogger<PortfolioChatController> logger)
    {
        _geminiChatService = geminiChatService;
        _analyticsService = analyticsService;
        _logger = logger;
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicyName)]
    public async Task<ActionResult<PortfolioChatResponseDto>> Chat(
        [FromBody] PortfolioChatRequestDto request,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { message = "El mensaje es obligatorio y no puede estar vacío." });
        }

        var trimmedMessage = request.Message.Trim();
        if (trimmedMessage.Length > 300)
        {
            return BadRequest(new { message = "El mensaje no puede superar los 300 caracteres." });
        }

        try
        {
            var reply = await _geminiChatService.SendMessageAsync(
                trimmedMessage,
                request.History,
                cancellationToken);

            await _analyticsService.RegistrarChatAsync(
                mensajeUsuario: trimmedMessage,
                respuestaModelo: reply,
                ip: HttpContext.Connection.RemoteIpAddress?.ToString(),
                userAgent: Request.Headers.UserAgent.ToString(),
                cancellationToken: cancellationToken);

            return Ok(new PortfolioChatResponseDto { Reply = reply });
        }
        catch (GeminiApiException ex)
        {
            return StatusCode((int)ex.StatusCode, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Error de configuración en el chatbot del portafolio.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "El asistente del portafolio no está configurado correctamente en el servidor."
            });
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                message = "El asistente tardó demasiado en responder. Intenta nuevamente."
            });
        }
    }
}
