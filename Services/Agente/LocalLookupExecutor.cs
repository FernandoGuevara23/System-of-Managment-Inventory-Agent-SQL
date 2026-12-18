using Microsoft.Extensions.Configuration;
using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public sealed class LocalLookupExecutor
{
    private readonly IConfiguration _configuration;

    public LocalLookupExecutor(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    internal async Task<QueryResultDto> ExecuteAsync(
        LocalLookupRequest request,
        CancellationToken cancellationToken)
    {
        // Nunca reutilizar AgentConnection ni la conexión general.
        string? connectionString =
            _configuration.GetConnectionString("AgentConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "AgentConnection no configurada."
            );
        }

        var stopwatch = Stopwatch.StartNew();
        var result = new QueryResultDto();

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = LocalLookupPlanner.BuildCommand(request);
        command.Connection = connection;

        await using var reader = await command.ExecuteReaderAsync(
            CommandBehavior.SingleResult, cancellationToken);

        for (int i = 0; i < reader.FieldCount; i++)
            result.Columns.Add(reader.GetName(i));

        while (await reader.ReadAsync(cancellationToken))
        {
            if (result.Rows.Count >= LocalLookupPlanner.MaxRows)
            {
                result.Truncated = true;
                break;
            }

            var row = new object?[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);

            result.Rows.Add(row);
        }

        stopwatch.Stop();
        result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
        return result;
    }
}
