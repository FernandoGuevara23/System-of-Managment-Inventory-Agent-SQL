using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.DTOs.Agent;

public class AgentResponseDto
{
    public Guid ConversationId { get; set; }

    public string? Domain { get; set; }

    public string Status { get; set; } = string.Empty;

    public string Question { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string? Intent { get; set; }

    public QueryResultDto? Data { get; set; }

    public long TotalTimeMs { get; set; }
}