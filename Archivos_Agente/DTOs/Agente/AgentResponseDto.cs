using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.DTOs.Agente;

public class AgentResponseDto
{
    public string Status { get; set; } = string.Empty;

    public string Question { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? Intent { get; set; }

    public QueryResultDto? Data { get; set; }

    public long TotalTimeMs { get; set; }

    public Guid ConversationId { get; set; }
}