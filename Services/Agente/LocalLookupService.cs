using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Microsoft.Data.SqlClient;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public sealed class LocalLookupService
{
    private readonly LocalLookupExecutor _executor;
    private readonly IConfiguration _configuration;
    private readonly ILogger<LocalLookupService> _logger;

    public LocalLookupService(
        LocalLookupExecutor executor,
        IConfiguration configuration,
        ILogger<LocalLookupService> logger)
    {
        _executor = executor;
        _configuration = configuration;
        _logger = logger;
    }

    // Ruta local aislada. No utiliza LlmService, SqlGeneratorService,
    // el validador generativo ni la memoria que se envía al modelo.
    public async Task<AgentResponseDto> LookupAsync(
        ClaimsPrincipal user,
        string? question,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        // Segunda comprobación: también protege futuras llamadas
        // desde AgentService. user proviene del contexto autenticado.
        if (!AgentLocalAccess.IsAllowed(user, _configuration))
            throw new UnauthorizedAccessException();

        var stopwatch = Stopwatch.StartNew();
        var response = new AgentResponseDto
        {
            Question = question ?? string.Empty,
            ConversationId = conversationId
        };

        AgentResponseDto Finish(string status, string message)
        {
            stopwatch.Stop();
            response.Status = status;
            response.Message = message;
            response.TotalTimeMs = stopwatch.ElapsedMilliseconds;
            return response;
        }

        var parsed = LocalLookupPlanner.Parse(question);
        if (parsed.Status != LocalLookupStatus.Matched ||
            parsed.Request is null)
        {
            return Finish("clarification",
                "Indica una búsqueda local por Service Tag, hostname, " +
                "nómina o nombre del empleado.");
        }

        var request = parsed.Request;
        response.Domain = request.Domain;
        response.Intent = request.Kind.ToString();

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;

        try
        {
            // En una relación, verificar la persona primero.
            if (request.Kind == LocalLookupKind.EquiposPorNombreEmpleado ||
                request.Kind == LocalLookupKind.EquiposPorNominaEmpleado)
            {
                var employeeRequest = new LocalLookupRequest(
                    request.ResolveEmployeeFirst
                        ? LocalLookupKind.EmpleadoPorNombre
                        : LocalLookupKind.EmpleadoPorNomina,
                    request.Value);

                var candidates = await _executor.ExecuteAsync(employeeRequest, ct);

                if (candidates.Rows.Count == 0)
                    return Finish("success",
                        "No se encontró un empleado que coincida con la búsqueda.");

                if (candidates.Truncated || candidates.Rows.Count != 1)
                {
                    response.Domain = "empleados";
                    response.Data = candidates;
                    return Finish("clarification",
                        "Hay varios empleados que coinciden. " +
                        "Selecciona la nómina del empleado correcto y vuelve a preguntar.");
                }

                // Nunca interpretar un nombre como una nómina.
                int payrollIndex = -1;
                for (int i = 0; i < candidates.Columns.Count; i++)
                {
                    if (string.Equals(candidates.Columns[i], "Payroll",
                        StringComparison.OrdinalIgnoreCase))
                    {
                        payrollIndex = i;
                        break;
                    }
                }

                if (payrollIndex < 0 ||
                    candidates.Rows[0][payrollIndex] is not int payroll)
                    throw new InvalidOperationException(
                        "La vista no devolvió una nómina válida.");

                var equipmentRequest = new LocalLookupRequest(
                    LocalLookupKind.EquiposPorNominaEmpleado,
                    payroll.ToString(CultureInfo.InvariantCulture));

                var equipment = await _executor.ExecuteAsync(equipmentRequest, ct);
                response.Data = equipment;

                if (equipment.Rows.Count == 0)
                    return Finish("success",
                        "Se encontró el empleado, pero no tiene equipos asignados actualmente.");

                return Finish("success", equipment.Truncated
                    ? $"Se muestran los primeros {equipment.Rows.Count} equipos asignados. Hay más resultados."
                    : $"El empleado tiene {equipment.Rows.Count} " +
                      (equipment.Rows.Count == 1 ? "equipo asignado actualmente." :
                                                  "equipos asignados actualmente."));
            }

            var result = await _executor.ExecuteAsync(request, ct);
            response.Data = result;

            if (result.Rows.Count == 0)
                return Finish("success", "No se encontraron coincidencias.");

            if (result.Truncated || result.Rows.Count > 1)
            {
                return Finish("clarification",
                    request.Domain == "empleados"
                        ? "Hay varias coincidencias. Especifica la nómina del empleado. " +
                          (result.Truncated ? "Se muestran las primeras 20." : "")
                        : "Hay varias coincidencias. Especifica el Service Tag.");
            }

            return Finish("success", request.Domain == "empleados"
                ? "Se encontró el empleado. Consulta su información en la tabla."
                : "Se encontró el equipo. Consulta su información en la tabla.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Tiempo máximo agotado en la búsqueda local.");
            return Finish("unavailable", "La búsqueda excedió el tiempo permitido.");
        }
        catch (SqlException ex)
        {
            // Registrar solo código de error, no SQL, parámetros,
            // cadenas de conexión ni información del empleado.
            _logger.LogWarning("Error SQL en búsqueda local. Código: {Number}", ex.Number);
            return Finish("unavailable", "No fue posible consultar los datos en este momento.");
        }
        catch (InvalidOperationException)
        {
            _logger.LogWarning("Configuración o estructura de búsqueda local no disponible.");
            return Finish("unavailable", "La búsqueda local no está disponible.");
        }
    }
}
