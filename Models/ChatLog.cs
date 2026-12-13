using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PortafolioApi.Models;

[Table("chat_logs")]
public class ChatLog
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Required]
    [MaxLength(300)]
    [Column("mensaje_usuario")]
    public string MensajeUsuario { get; set; } = string.Empty;

    [Required]
    [Column("respuesta_modelo")]
    public string RespuestaModelo { get; set; } = string.Empty;

    [MaxLength(64)]
    [Column("ip")]
    public string? Ip { get; set; }

    [MaxLength(500)]
    [Column("user_agent")]
    public string? UserAgent { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }
}
