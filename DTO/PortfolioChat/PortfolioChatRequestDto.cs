using System.ComponentModel.DataAnnotations;

namespace PortafolioApi.DTOs.PortfolioChat;

public class PortfolioChatRequestDto
{
    [Required(ErrorMessage = "El mensaje es obligatorio.")]
    [MaxLength(300, ErrorMessage = "El mensaje no puede superar los 300 caracteres.")]
    public string Message { get; set; } = string.Empty;

    public List<ChatHistoryMessageDto>? History { get; set; }
}

public class ChatHistoryMessageDto
{
    public string Role { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}
