using PortafolioApi.DTOs.LeadHunter;
using PortafolioApi.Models;

namespace PortafolioApi.Services;

public interface ILeadAnalyzerService
{
    Task<LeadAnalysisRunResultDto> AnalyzeAndSaveLeadsAsync(CancellationToken cancellationToken = default);
    Task<JobLead> RewriteDraftAsync(JobLead lead, string instruction, CancellationToken cancellationToken = default);
    LeadHunterLastRunDiagnosticsDto? GetLastRunDiagnostics();
}
