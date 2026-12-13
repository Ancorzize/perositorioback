using PortafolioApi.Models;

namespace PortafolioApi.Services;

public sealed record WhatsAppSendResult(int StatusCode, string ResponseBody, bool IsSuccess);

public interface IWhatsAppService
{
    Task<WhatsAppSendResult> SendTextMessageAsync(
        string toPhoneNumber,
        string message,
        bool throwOnError = true,
        CancellationToken cancellationToken = default);

    Task NotifyNewLeadAsync(JobLead lead, CancellationToken cancellationToken = default);
}
