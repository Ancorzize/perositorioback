using PortafolioApi.DTOs.LeadHunter;

namespace PortafolioApi.Services;

public interface IJobScraperService
{
    Task<List<ScrapedJobDto>> FetchRelevantJobsAsync(CancellationToken cancellationToken = default);
}
