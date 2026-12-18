namespace TRG2._0_VNET.DTOs.Agente
{
    public class DatabaseSchemaDto
    {
        public string Dialect { get; set; } = "T-SQL";

        public List<ViewSchemaDto> Views { get; set; } = new();

    }
}
