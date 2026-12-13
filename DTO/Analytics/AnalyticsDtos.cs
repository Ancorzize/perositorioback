using System.ComponentModel.DataAnnotations;

namespace PortafolioApi.DTOs.Analytics;

public class VisitaCreateDto
{
    [MaxLength(50)]
    public string? Evento { get; set; }

    [MaxLength(200)]
    public string? Ruta { get; set; }

    [MaxLength(500)]
    public string? Referrer { get; set; }
}

public class AnalyticsSummaryDto
{
    public long TotalVisitas { get; set; }
    public long VisitasUltimos7Dias { get; set; }
    public long TotalDescargasPdf { get; set; }
    public long TotalConsultasChat { get; set; }
    public long ConsultasChatUltimos7Dias { get; set; }
    public List<ReferrerStatDto> TopReferrers { get; set; } = [];
    public List<ChatLogItemDto> UltimasConsultasChat { get; set; } = [];
    public List<VisitaItemDto> UltimasVisitas { get; set; } = [];
}

public class ReferrerStatDto
{
    public string Origen { get; set; } = string.Empty;
    public int Total { get; set; }
}

public class ChatLogItemDto
{
    public long Id { get; set; }
    public string MensajeUsuario { get; set; } = string.Empty;
    public string RespuestaModelo { get; set; } = string.Empty;
    public string? Ip { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class VisitaItemDto
{
    public long Id { get; set; }
    public string Evento { get; set; } = string.Empty;
    public string? Ruta { get; set; }
    public string? Referrer { get; set; }
    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
    public DateTime CreatedAt { get; set; }
}
