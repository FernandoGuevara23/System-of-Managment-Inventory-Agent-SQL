using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics;
using System.Text.Json;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class SqlExecutor
{
    private readonly string _connectionString;
    private readonly SqlValidator _validator;

    private const int MaxRows = 100;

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

    public async Task<QueryResultDto> ExecuteAsync(
        string sql,
        IReadOnlyDictionary<string, JsonElement> parameters,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar nuevamente antes de ejecutar.
        var validation = _validator.Validate(
            sql,
            parameters
        );

        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                "Consulta SQL no autorizada.");
        }

        // 2. Preparar resultado y medir tiempo.
        var result = new QueryResultDto();
        var stopwatch = Stopwatch.StartNew();

        // 3. Establecer límite global de ejecución.
        using var timeout =
            CancellationTokenSource
                .CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        var ct = timeout.Token;

        // 4. Abrir la conexión de solo lectura.
        await using var connection =
            new SqlConnection(_connectionString);

        await connection.OpenAsync(ct);

        // 5. Preparar el comando.
        await using var command =
            new SqlCommand(sql, connection);

        command.CommandType = CommandType.Text;
        command.CommandTimeout = 10;

        // 6. Agregar parámetros.
        foreach (var item in parameters)
        {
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
                        "Tipo de parámetro no autorizado.");
            }
        }

        // 7. Ejecutar la consulta.
        await using var reader =
            await command.ExecuteReaderAsync(
                CommandBehavior.SingleResult,
                ct
            );

        // 8. Recuperar nombres de columnas.
        for (int i = 0; i < reader.FieldCount; i++)
        {
            result.Columns.Add(reader.GetName(i));
        }

        // 9. Recuperar los registros.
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

        // 10. Finalizar medición.
        stopwatch.Stop();

        result.ExecutionTimeMs =
            stopwatch.ElapsedMilliseconds;

        return result;
    }
}