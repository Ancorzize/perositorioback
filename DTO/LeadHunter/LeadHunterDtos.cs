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

public class JobScrapeStatsDto
{
    public int GetOnBoardFetched { get; set; }
    public int ComputrabajoFetched { get; set; }
    public int ComputrabajoDetailsFetched { get; set; }
    public int? ComputrabajoStatusCode { get; set; }
    public bool RemotiveFallbackUsed { get; set; }
    public int ColombiaRssFetched { get; set; }
    public int OtherSourcesFetched { get; set; }
    public int DiscardedByDuplicate { get; set; }
    public int DiscardedByLanguageOrEnglish { get; set; }
    public int DiscardedByLocationOrStack { get; set; }
    public int SelectedForAnalysis { get; set; }
}

public class JobScrapeResultDto
{
    public List<ScrapedJobDto> Jobs { get; set; } = [];
    public JobScrapeStatsDto Stats { get; set; } = new();
}

public class LeadAnalysisRunResultDto
{
    public int ScrapedCount { get; set; }
    public int AnalyzedCount { get; set; }
    public int SavedCount { get; set; }
    public int NotifiableCount { get; set; }
    public List<JobLead> SavedLeads { get; set; } = [];
    public List<JobLead> NotifiableLeads { get; set; } = [];
    public JobScrapeStatsDto ScrapeStats { get; set; } = new();
}

public class LeadHunterLastRunDiagnosticsDto
{
    public DateTime ExecutedAtUtc { get; set; }
    public int GetOnBoardFetched { get; set; }
    public int ComputrabajoFetched { get; set; }
    public int ComputrabajoDetailsFetched { get; set; }
    public int? ComputrabajoStatusCode { get; set; }
    public bool RemotiveFallbackUsed { get; set; }
    public int ColombiaRssFetched { get; set; }
    public int OtherSourcesFetched { get; set; }
    public int DiscardedByDuplicate { get; set; }
    public int DiscardedByLanguageOrEnglish { get; set; }
    public int DiscardedByLocationOrStack { get; set; }
    public int AnalyzedByGemini { get; set; }
    public int SavedCount { get; set; }
    public int NotifiableCount { get; set; }
}
