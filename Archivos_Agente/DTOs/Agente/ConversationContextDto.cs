using System.Text.Json;

namespace TRG2._0_VNET.DTOs.Agente;

public class ConversationContextDto
{
    public string LastQuestion { get; init; }
        = string.Empty;

    public string LastSql { get; init; }
        = string.Empty;

    public Dictionary<string, JsonElement> Parameters
    { get; init; } = new();
}