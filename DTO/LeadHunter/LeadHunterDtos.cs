using PortafolioApi.Models;

namespace PortafolioApi.DTOs.LeadHunter;

public class ScrapedJobDto
{
    public string ExternalId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Company { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string JobUrl { get; set; } = string.Empty;
    public string? ContactEmail { get; set; }
    public string CleanDescription { get; set; } = string.Empty;
    public DateTime? PublishedAt { get; set; }
}

public class LeadAnalysisRunResultDto
{
    public int ScrapedCount { get; set; }
    public int AnalyzedCount { get; set; }
    public int SavedCount { get; set; }
    public List<JobLead> SavedLeads { get; set; } = [];
}
