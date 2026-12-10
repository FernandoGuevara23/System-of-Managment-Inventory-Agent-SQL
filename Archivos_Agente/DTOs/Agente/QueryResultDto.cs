namespace TRG2._0_VNET.DTOs.Agente
{
    public class QueryResultDto
    {
        public List<string> Columns { get; set; } = new();

        public List<object?[]> Rows { get; set; } = new();

        public int RowCount => Rows.Count;

        public bool Truncated { get; set; }

        public long ExecutionTimeMs { get; set; }
    }
}
