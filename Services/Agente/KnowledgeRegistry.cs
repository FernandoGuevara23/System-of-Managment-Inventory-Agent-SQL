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
            ),

            // Dominio relacional ya habilitado en la etapa anterior.
            ["movimientos_equipos"] = new(
                "movimientos_equipos",
                "agenteia",
                "MovimientosEquipos",
                "movimientos_equipos.json",
                Array.AsReadOnly(new[]
                {
                    "Movimiento_Id",
                    "Service_Tag",
                    "Accion",
                    "Fecha",
                    "Modulo",
                    "Marca_Actual",
                    "Modelo_Actual",
                    "Tipo_Equipo_Actual",
                    "Estado_Actual",
                    "Proyecto_Actual",
                    "Existe_En_Inventario"
                })
            ),

            // Nuevos dominios preparados. AllowedColumns es la lista
            // para SQL GENERADO; no incluye nombres, nóminas ni managers.
            // Las búsquedas de identidad usarán consultas locales fijas.
            ["equipos_detalle"] = new(
                "equipos_detalle",
                "agenteia",
                "EquiposDetalle",
                "equipos_detalle.json",
                Array.AsReadOnly(new[]
                {
                    "Service_Tag",
                    "Hostname",
                    "Marca",
                    "Modelo",
                    "Tipo_Equipo",
                    "Tipo_Equipo_Catalogo",
                    "Categoria",
                    "Estado",
                    "Ubicacion",
                    "Proyecto",
                    "Fecha_Creacion",
                    "Departamento",
                    "Area",
                    "Centro_Costos",
                    "Tiene_Empleado_Asignado",
                    "Tiene_Registro_Telefono",
                    "Total_Cartas_Registradas"
                })
            ),

            ["empleados"] = new(
                "empleados",
                "agenteia",
                "Empleados",
                "empleados.json",
                Array.AsReadOnly(new[]
                {
                    "Departamento",
                    "Area",
                    "Puesto",
                    "Centro_Costos",
                    "Estado_Empleado",
                    "Total_Equipos_Asignados",
                    "Total_Telefonos_Asignados"
                })
            )
        };

    // CONTROL DE ACTIVACIÓN:
    // Mantener equipos_detalle y empleados deshabilitados hasta que
    // terminemos la autorización, búsqueda local, contexto y validación.
    private static readonly HashSet<string> EnabledDomains =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "inventario",
            "movimientos",
            "movimientos_equipos"
        };

    // Obtener solo un dominio autorizado para consultas.
    // Se preserva la API que utilizan los servicios existentes.
    public static DomainDefinition Get(string domain)
    {
        if (!Exists(domain))
        {
            throw new ArgumentException(
                "Dominio de conocimiento no autorizado o aún no habilitado.",
                nameof(domain)
            );
        }

        return Domains[domain];
    }

    // Existencia AUTORIZADA para consultas.
    // AgentService, SqlValidator y SqlExecutor usan este control.
    public static bool Exists(string domain)
    {
        return !string.IsNullOrWhiteSpace(domain) &&
            Domains.ContainsKey(domain) &&
            EnabledDomains.Contains(domain);
    }

    // Existencia en el catálogo, aunque no esté habilitado.
    // No utilizar como comprobación de autorización SQL.
    public static bool IsRegistered(string domain)
    {
        return !string.IsNullOrWhiteSpace(domain) &&
            Domains.ContainsKey(domain);
    }

    // Solo metadatos para comparar la configuración del catálogo.
    // NO utilizar para obtener autorización ni ejecutar consultas.
    internal static DomainDefinition GetRegisteredDefinition(string domain)
    {
        if (!IsRegistered(domain))
        {
            throw new ArgumentException(
                "Dominio no registrado en el catálogo.",
                nameof(domain)
            );
        }

        return Domains[domain];
    }
}
