using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class SqlExecutor
{
    private readonly string _connectionString;
    private readonly SqlValidator _validator;

    private const int MaxRows = 100;
    private const int CommandTimeoutSeconds = 10;
    private const int GlobalTimeoutSeconds = 15;

    public SqlExecutor(
        IConfiguration configuration,
        SqlValidator validator)
    {
        _connectionString = configuration
            .GetConnectionString("AgentConnection")
            ?? throw new InvalidOperationException(
                "AgentConnection no configurada.");

        _validator = validator;
    }

    public Task<QueryResultDto> ExecuteAsync(
        string sql,
        IReadOnlyDictionary<string, JsonElement> parameters,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(
            "inventario",
            sql,
            parameters,
            cancellationToken
        );
    }

    public async Task<QueryResultDto> ExecuteAsync(
        string domain,
        string sql,
        IReadOnlyDictionary<string, JsonElement> parameters,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar dominio.

        if (!KnowledgeRegistry.Exists(domain))
        {
            throw new InvalidOperationException(
                "Dominio no autorizado.");
        }

        var definition = KnowledgeRegistry.Get(domain);

        // 2. Validar consulta SQL.

        var validation = _validator.Validate(
            definition.Id,
            sql,
            parameters
        );

        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                $"Consulta SQL no autorizada: " +
                $"{validation.Message}"
            );
        }

        // 3. Validar y convertir parámetros temporales.

        var temporalParameters =
            ReadTemporalParameters(parameters);

        // 4. Preparar resultado.

        var result = new QueryResultDto();

        var stopwatch = Stopwatch.StartNew();

        // 5. Configurar tiempo máximo de ejecución.

        using var timeout =
            CancellationTokenSource
                .CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(
            TimeSpan.FromSeconds(GlobalTimeoutSeconds)
        );

        var ct = timeout.Token;

        // 6. Abrir conexión independiente.

        await using var connection =
            new SqlConnection(_connectionString);

        await connection.OpenAsync(ct);

        // 7. Preparar consulta.

        await using var command =
            new SqlCommand(sql, connection);

        command.CommandType = CommandType.Text;

        command.CommandTimeout =
            CommandTimeoutSeconds;

        // 8. Agregar parámetros tipados.

        foreach (var item in parameters)
        {
            var normalizedName =
                NormalizeParameterName(item.Key);

            // Parámetros temporales.

            if (temporalParameters.TryGetValue(
                normalizedName,
                out var dateValue))
            {
                command.Parameters.Add(
                    item.Key,
                    SqlDbType.DateTime
                ).Value = dateValue;

                continue;
            }

            // Parámetros convencionales.

            switch (item.Value.ValueKind)
            {
                case JsonValueKind.String:

                    command.Parameters.Add(
                        item.Key,
                        SqlDbType.VarChar,
                        200
                    ).Value = item.Value.GetString()!;

                    break;

                case JsonValueKind.Number:

                    command.Parameters.Add(
                        item.Key,
                        SqlDbType.Int
                    ).Value = item.Value.GetInt32();

                    break;

                default:

                    throw new InvalidOperationException(
                        "Tipo de parámetro no autorizado."
                    );
            }
        }

        // 9. Ejecutar consulta.

        await using var reader =
            await command.ExecuteReaderAsync(
                CommandBehavior.SingleResult,
                ct
            );

        // 10. Recuperar columnas.

        for (int i = 0; i < reader.FieldCount; i++)
        {
            result.Columns.Add(
                reader.GetName(i)
            );
        }

        // 11. Recuperar filas.

        while (await reader.ReadAsync(ct))
        {
            if (result.Rows.Count >= MaxRows)
            {
                result.Truncated = true;

                command.Cancel();

                break;
            }

            var row = new object?[reader.FieldCount];

            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[i] = reader.IsDBNull(i)
                    ? null
                    : reader.GetValue(i);
            }

            result.Rows.Add(row);
        }

        // 12. Finalizar medición.

        stopwatch.Stop();

        result.ExecutionTimeMs =
            stopwatch.ElapsedMilliseconds;

        return result;
    }

  

    private static Dictionary<string, DateTime>
        ReadTemporalParameters(
            IReadOnlyDictionary<string, JsonElement> parameters)
    {
        var result = new Dictionary<string, DateTime>(
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var item in parameters)
        {
            var name = NormalizeParameterName(item.Key);

            bool isTemporal =
                name.Equals(
                    "desde",
                    StringComparison.OrdinalIgnoreCase
                )
                ||
                name.Equals(
                    "hasta",
                    StringComparison.OrdinalIgnoreCase
                );

            if (!isTemporal)
                continue;

            if (item.Value.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException(
                    $"El parámetro @{name} debe ser una fecha.");
            }

            var value = item.Value.GetString();

            if (!DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
            {
                throw new InvalidOperationException(
                    $"Fecha inválida en @{name}. " +
                    "Formato esperado: yyyy-MM-dd."
                );
            }

            // SQL Server datetime admite fechas desde 1753.

            if (date < new DateOnly(1753, 1, 1))
            {
                throw new InvalidOperationException(
                    $"Fecha fuera del rango SQL en @{name}."
                );
            }

            var dateTime = date.ToDateTime(
                TimeOnly.MinValue
            );

            if (!result.TryAdd(name, dateTime))
            {
                throw new InvalidOperationException(
                    $"Parámetro temporal duplicado: @{name}."
                );
            }
        }

        // Si no existen fechas, continuar normalmente.

        if (result.Count == 0)
            return result;

        // Los intervalos requieren ambos límites.

        if (!result.TryGetValue("desde", out var desde)
            ||
            !result.TryGetValue("hasta", out var hasta))
        {
            throw new InvalidOperationException(
                "El intervalo requiere @desde y @hasta."
            );
        }

        // Comprobar que el intervalo sea válido.

        if (desde >= hasta)
        {
            throw new InvalidOperationException(
                "@desde debe ser anterior a @hasta."
            );
        }

        return result;
    }

    private static string NormalizeParameterName(string name)
    {
        return name.StartsWith(
            "@",
            StringComparison.Ordinal
        )
            ? name[1..]
            : name;
    }
}