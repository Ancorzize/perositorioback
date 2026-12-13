using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PortafolioApi.Models;

[Table("proyecto")]
public class Proyecto
{
    [Key]
    [Column("id")]
    public long Id { get; set; }

    [Required]
    [MaxLength(150)]
    [Column("nombre")]
    public string Nombre { get; set; } = string.Empty;

    [Column("descripcion")]
    public string? Descripcion { get; set; }

    [Column("fecha")]
    public DateTime? Fecha { get; set; }

    [MaxLength(500)]
    [Column("url_demo")]
    public string? UrlDemo { get; set; }

    [MaxLength(500)]
    [Column("url_repositorio")]
    public string? UrlRepositorio { get; set; }

    [Column("imagen_base64")]
    public string? ImagenBase64 { get; set; }

    [MaxLength(100)]
    [Column("mime_type")]
    public string? MimeType { get; set; }

    [Column("destacado")]
    public bool Destacado { get; set; }

    [Column("orden")]
    public int Orden { get; set; }

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTime UpdatedAt { get; set; }
}
