using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;

// Etapa 1: planeación de búsquedas locales. NO abre conexión,
// NO ejecuta consultas y NO llama a Groq. Se integrará después
// de verificar la sesión y autorización de IT.
internal enum LocalLookupKind
{
    EquipoPorServiceTag,
    EquipoPorHostname,
    EmpleadoPorNomina,
    EmpleadoPorNombre,
    EquiposPorNominaEmpleado,
    EquiposPorNombreEmpleado
}

internal enum LocalLookupStatus
{
    NotDetected,
    Clarification,
    Matched
}

internal sealed record LocalLookupRequest(LocalLookupKind Kind, string Value)
{
    // Para equipos por nombre, primero localizar candidatos de empleado.
    // Solo si el resultado identifica a UNA persona se buscarán sus equipos.
    public bool ResolveEmployeeFirst =>
        Kind == LocalLookupKind.EquiposPorNombreEmpleado;

    public string Domain => Kind switch
    {
        LocalLookupKind.EmpleadoPorNomina or LocalLookupKind.EmpleadoPorNombre
            => "empleados",
        _ => "equipos_detalle"
    };
}

internal sealed record LocalLookupParseResult(
    LocalLookupStatus Status, LocalLookupRequest? Request);

internal static class LocalLookupPlanner
{
    internal const int MaxRows = 20;
    private const int CommandTimeoutSeconds = 10;
    private const int MaxQuestionLength = 1000;

    private const RegexOptions RxOptions =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(150);

    private const string Verb =
        @"(?:busca(?:r)?|muestra|mu[eé]strame|consulta|dame|encuentra|lista)";

    private const string TagLabel = @"(?:service[ _]+tag)";
    private const string PayrollLabel = @"(?:(?:n[uú]mero\s+de\s+)?n[oó]mina|payroll)";

    // Capturar el valor original: no quitar tildes ni transformar
    // los identificadores al normalizar la pregunta.
    private static readonly (LocalLookupKind Kind, Regex Pattern)[] Patterns =
    {
        (LocalLookupKind.EquiposPorNominaEmpleado, Rx(
            @"^(?:(?:qu[eé]\s+equipos\s+tiene)|(?:"+Verb+
            @"\s+(?:los\s+)?equipos\s+(?:del|de\s+un)))\s+(?:(?:el|un)\s+)?empleado\s+(?:con|por)\s+"+
            PayrollLabel+@"(?:\s*[:=]\s*|\s+)(?<value>.+)$")),

        (LocalLookupKind.EquiposPorNombreEmpleado, Rx(
            @"^(?:(?:qu[eé]\s+equipos\s+tiene)|(?:"+Verb+
            @"\s+(?:los\s+)?equipos\s+(?:del|de\s+un)))\s+(?:(?:el|un)\s+)?empleado\s+(?:con|por)\s+nombre(?:\s*[:=]\s*|\s+)(?<value>.+)$")),

        (LocalLookupKind.EquipoPorServiceTag, Rx(
            @"^(?:"+Verb+@"\s+(?:el\s+|un\s+)?equipo|qui[eé]n\s+tiene\s+asignado\s+el\s+equipo)\s+(?:con|por)\s+"+
            TagLabel+@"(?:\s*[:=]\s*|\s+)(?<value>.+)$")),

        (LocalLookupKind.EquipoPorHostname, Rx(
            @"^(?:"+Verb+@"\s+(?:el\s+|un\s+)?equipo|qui[eé]n\s+tiene\s+asignado\s+el\s+equipo)\s+(?:con|por)\s+hostname(?:\s*[:=]\s*|\s+)(?<value>.+)$")),

        (LocalLookupKind.EmpleadoPorNomina, Rx(
            "^"+Verb+@"\s+(?:al\s+|el\s+|un\s+)?empleado\s+(?:con|por)\s+"+
            PayrollLabel+@"(?:\s*[:=]\s*|\s+)(?<value>.+)$")),

        (LocalLookupKind.EmpleadoPorNombre, Rx(
            "^"+Verb+@"\s+(?:al\s+|el\s+|un\s+)?empleado\s+(?:con|por)\s+nombre(?:\s*[:=]\s*|\s+)(?<value>.+)$"))
    };

    // Una pregunta que parece una búsqueda directa pero no respeta
    // los formatos admitidos debe aclararse, no enviarse al LLM.
    // No equivale a un detector general de información personal.
    private static readonly Regex LooksLikeLookup = Rx(
        @"^(?:" + Verb + @"\s+(?:(?:al|el|un)\s+)?(?:empleado|equipo)\b" +
        @"|qu[eé]\s+equipos\s+tiene\b" +
        @"|" + Verb + @"\s+(?:los\s+)?equipos\s+(?:del|de\s+un)\s+empleado\b" +
        @"|qui[eé]n\s+tiene\s+asignado\s+el\s+equipo\b)");

    private static readonly Regex AssetIdPattern = Rx(
        @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,49}\z");

    // Las búsquedas parciales aceptan letras y separadores de nombres.
    // Se excluyen comodines SQL y caracteres de control.
    private static readonly Regex PersonNamePattern = Rx(
        @"\A[\p{L}\p{M}][\p{L}\p{M} .,'’\-]*\z");

    private static Regex Rx(string pattern) =>
        new(pattern, RxOptions, RxTimeout);

    public static LocalLookupParseResult Parse(string? question)
    {
        if (string.IsNullOrWhiteSpace(question) ||
            question.Length > MaxQuestionLength)
            return new(LocalLookupStatus.Clarification, null);

        string text = question.Trim().TrimStart('¿').TrimEnd('?').Trim();

        try
        {
            foreach (var (kind, pattern) in Patterns)
            {
                var match = pattern.Match(text);
                if (!match.Success)
                    continue;

                if (!TryNormalizeValue(kind, match.Groups["value"].Value,
                        out string value))
                    return new(LocalLookupStatus.Clarification, null);

                return new(LocalLookupStatus.Matched, new(kind, value));
            }

            return new(LooksLikeLookup.IsMatch(text)
                ? LocalLookupStatus.Clarification
                : LocalLookupStatus.NotDetected, null);
        }
        catch (RegexMatchTimeoutException)
        {
            return new(LocalLookupStatus.Clarification, null);
        }
    }

    private static bool TryNormalizeValue(
        LocalLookupKind kind, string? input, out string value)
    {
        value = (input ?? "").Trim();
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') ||
             (value[0] == '\'' && value[^1] == '\'')))
            value = value[1..^1].Trim();

        switch (kind)
        {
            case LocalLookupKind.EquipoPorServiceTag:
            case LocalLookupKind.EquipoPorHostname:
                return value.Length is > 0 and <= 50 &&
                    AssetIdPattern.IsMatch(value);

            case LocalLookupKind.EmpleadoPorNomina:
            case LocalLookupKind.EquiposPorNominaEmpleado:
                if (value.Length > 10 ||
                    !int.TryParse(value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int payroll) ||
                    payroll < 0)
                    return false;
                value = payroll.ToString(CultureInfo.InvariantCulture);
                return true;

            case LocalLookupKind.EmpleadoPorNombre:
            case LocalLookupKind.EquiposPorNombreEmpleado:
                return value.Length is >= 2 and <= 150 &&
                    PersonNamePattern.IsMatch(value) &&
                    value.Count(char.IsLetter) >= 2;

            default:
                return false;
        }
    }

    // SQL fijo. La constante se define en código, no se recibe del usuario.
    // TOP 21 permite que el futuro lector detecte una fila adicional
    // y devuelva como máximo 20.
    private const string EquipmentSelect =
        "SELECT TOP (21) Service_Tag, Hostname, Marca, Modelo, Tipo_Equipo, " +
        "Estado, Proyecto, Payroll_Asignado, Nombre_Empleado, Departamento, " +
        "Tiene_Registro_Telefono, Total_Cartas_Registradas " +
        "FROM agenteia.EquiposDetalle WHERE ";

    private const string EmployeeSelect =
        "SELECT TOP (21) Payroll, Nombre_Empleado, Departamento, Area, Puesto, " +
        "Estado_Empleado, Total_Equipos_Asignados, Total_Telefonos_Asignados " +
        "FROM agenteia.Empleados WHERE ";

    // Devuelve un SqlCommand desconectado. Sigue siendo necesario
    // aplicar los controles de acceso antes de ejecutarlo.
    public static SqlCommand BuildCommand(LocalLookupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryNormalizeValue(request.Kind, request.Value, out var value))
            throw new ArgumentException("Valor de búsqueda inválido.");

        // Ningún texto de la pregunta se concatena con CommandText.
        string sql = request.Kind switch
        {
            LocalLookupKind.EquipoPorServiceTag =>
                EquipmentSelect + "Service_Tag = @tag ORDER BY Service_Tag;",
            LocalLookupKind.EquipoPorHostname =>
                EquipmentSelect + "Hostname = @hostname ORDER BY Service_Tag;",
            LocalLookupKind.EmpleadoPorNomina =>
                EmployeeSelect + "Payroll = @payroll ORDER BY Payroll;",
            LocalLookupKind.EquiposPorNominaEmpleado =>
                EquipmentSelect + "Payroll_Asignado = @payroll ORDER BY Service_Tag;",
            LocalLookupKind.EmpleadoPorNombre or LocalLookupKind.EquiposPorNombreEmpleado =>
                EmployeeSelect + "Nombre_Empleado LIKE @nombre ESCAPE '!' ORDER BY Nombre_Empleado, Payroll;",
            _ => throw new ArgumentException("Operación local no autorizada.")
        };

        var command = new SqlCommand(sql)
        {
            CommandType = CommandType.Text,
            CommandTimeout = CommandTimeoutSeconds
        };

        switch (request.Kind)
        {
            case LocalLookupKind.EquipoPorServiceTag:
                command.Parameters.Add("@tag", SqlDbType.VarChar, 50).Value = value;
                break;
            case LocalLookupKind.EquipoPorHostname:
                command.Parameters.Add("@hostname", SqlDbType.VarChar, 50).Value = value;
                break;
            case LocalLookupKind.EmpleadoPorNomina:
            case LocalLookupKind.EquiposPorNominaEmpleado:
                command.Parameters.Add("@payroll", SqlDbType.Int).Value =
                    int.Parse(value, CultureInfo.InvariantCulture);
                break;
            case LocalLookupKind.EmpleadoPorNombre:
            case LocalLookupKind.EquiposPorNombreEmpleado:
                command.Parameters.Add("@nombre", SqlDbType.VarChar, 152).Value =
                    "%" + EscapeLike(value) + "%";
                break;
        }

        return command;
    }

    private static string EscapeLike(string value) =>
        value.Replace("!", "!!").Replace("%", "!%")
             .Replace("_", "!_").Replace("[", "![");
}
