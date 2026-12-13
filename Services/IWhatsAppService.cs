using PortafolioApi.Models;

namespace PortafolioApi.Services;

public interface IWhatsAppService
{
    Task SendTextMessageAsync(string toPhoneNumber, string message, CancellationToken cancellationToken = default);
    Task NotifyNewLeadAsync(JobLead lead, CancellationToken cancellationToken = default);
}
