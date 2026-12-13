using PortafolioApi.DTOs.LeadHunter;

namespace PortafolioApi.Services;

public interface IJobScraperService
{
    Task<JobScrapeResultDto> ScrapeAllJobsAsync(CancellationToken cancellationToken = default);
    Task<List<ScrapedJobDto>> FetchRelevantJobsAsync(CancellationToken cancellationToken = default);
    Task<JobScrapeResultDto> FetchRelevantJobsWithStatsAsync(CancellationToken cancellationToken = default);
}
