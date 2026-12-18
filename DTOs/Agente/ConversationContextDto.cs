using System.Text.Json;

namespace TRG2._0_VNET.DTOs.Agent;

public class ConversationContextDto
{
    public string Domain { get; init; } = "inventario";

    public string LastQuestion { get; init; }
        = string.Empty;

    public string LastSql { get; init; }
        = string.Empty;

    public Dictionary<string, JsonElement> Parameters
    { get; init; } = new();
}