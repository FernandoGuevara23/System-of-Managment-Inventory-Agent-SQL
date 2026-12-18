using System.Text.Json;

namespace TRG2._0_VNET.DTOs.Agente
{
    public class SqlGenerationDto
    {
        public string Status { get; set; } = string.Empty;

        public string Intent { get; set; } = string.Empty;

        public string? Sql { get; set; }

        public Dictionary<string, JsonElement> Parameters
        { get; set; } = new();

        public string Explanation { get; set; } = string.Empty;
    }
}
