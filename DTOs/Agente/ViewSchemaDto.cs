namespace TRG2._0_VNET.DTOs.Agente
{
    public class ViewSchemaDto
    {

        public string Schema { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public List<ColumnSchemaDto> Columns { get; set; } = new();
    }
}
