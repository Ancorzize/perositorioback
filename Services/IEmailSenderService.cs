using PortafolioApi.Models;

namespace PortafolioApi.Services;

public interface IEmailSenderService
{
    Task<JobLead> SendLeadEmailAsync(JobLead lead, CancellationToken cancellationToken = default);
}
