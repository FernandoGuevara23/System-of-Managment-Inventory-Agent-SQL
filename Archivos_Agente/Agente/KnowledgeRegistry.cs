namespace TRG2._0_VNET.Services.Agente;

public static class KnowledgeRegistry
{
    public record DomainDefinition(
        string Id,
        string Schema,
        string View,
        string KnowledgeFile,
        IReadOnlyList<string> AllowedColumns
    );

    private static readonly Dictionary<string, DomainDefinition>
        Domains = new(StringComparer.OrdinalIgnoreCase)
        {
            ["inventario"] = new(
            "inventario",
            "agenteia",
            "Inventario",
            "inventario.json",
            Array.AsReadOnly(new[]
            {
                "Service_Tag",
                "Marca",
                "Modelo",
                "Tipo_Equipo",
                "Categoria",
                "Estado",
                "Tiene_Empleado_Asignado",
                "Departamento",
                "Area",
                "Proyecto",
                "Ubicacion",
                "Fecha_Creacion"
            })
        ),

            ["movimientos"] = new(
            "movimientos",
            "agenteia",
            "Movimientos",
            "movimientos.json",
            Array.AsReadOnly(new[]
            {
                "Movimiento_Id",
                "Service_Tag",
                "Accion",
                "Fecha",
                "Modulo"
            })
        )
        };

    public static DomainDefinition Get(string domain)
    {
        if (!Domains.TryGetValue(domain, out var definition))
        {
            throw new ArgumentException(
                "Dominio de conocimiento no autorizado.",
                nameof(domain)
            );
        }

        return definition;
    }

    public static bool Exists(string domain)
    {
        return Domains.ContainsKey(domain);
    }
}