using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PortafolioApi.Models;

public enum JobLeadStatus
{
    PendingApproval = 0,
    Sent = 1,
    Ignored = 2
}

[Table("job_leads")]
public class JobLead
{
    [Key]
    [Column("id")]
    public int Id { get; set; }

    [Required]
    [MaxLength(200)]
    [Column("external_id")]
    public string ExternalId { get; set; } = string.Empty;

    [Required]
    [MaxLength(250)]
    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    [Column("company")]
    public string Company { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    [Column("source")]
    public string Source { get; set; } = string.Empty;

    [Required]
    [MaxLength(1000)]
    [Column("job_url")]
    public string JobUrl { get; set; } = string.Empty;

    [MaxLength(200)]
    [Column("contact_email")]
    public string? ContactEmail { get; set; }

    [Column("match_score")]
    public int MatchScore { get; set; }

    [Required]
    [MaxLength(500)]
    [Column("summary")]
    public string Summary { get; set; } = string.Empty;

    [Required]
    [MaxLength(250)]
    [Column("draft_subject")]
    public string DraftSubject { get; set; } = string.Empty;

    [Required]
    [Column("draft_email_body")]
    public string DraftEmailBody { get; set; } = string.Empty;

    [Required]
    [MaxLength(30)]
    [Column("status")]
    public JobLeadStatus Status { get; set; } = JobLeadStatus.PendingApproval;

    [Column("created_at")]
    public DateTime CreatedAt { get; set; }

    [Column("sent_at")]
    public DateTime? SentAt { get; set; }
}
