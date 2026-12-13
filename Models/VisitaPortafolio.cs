using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PortafolioApi.Models;

[Table("visitas_portafolio")]
public class VisitaPortafolio
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Required]
    [MaxLength(50)]
    [Column("evento")]
    public string Evento { get; set; } = "visita";

    [MaxLength(200)]
    [Column("ruta")]
    public string? Ruta { get; set; }

    [MaxLength(500)]
    [Column("referrer")]
    public string? Referrer { get; set; }

    [MaxLength(64)]
    [Column("ip")]
    public string? Ip { get; set; }

    [MaxLength(500)]
    [Column("user_agent")]
    public string? UserAgent { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }
}
