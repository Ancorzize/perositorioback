using PortafolioApi.DTOs.PortfolioChat;

namespace PortafolioApi.Services;

public interface IGeminiChatService
{
    Task<string> SendMessageAsync(
        string message,
        IReadOnlyList<ChatHistoryMessageDto>? history,
        CancellationToken cancellationToken = default);
}
