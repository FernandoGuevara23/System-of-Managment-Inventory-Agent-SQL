using Microsoft.Data.SqlClient;
using System.Data;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class SchemaService
{
    private readonly string _connectionString;

    public SchemaService(IConfiguration configuration)
    {
        _connectionString = configuration
            .GetConnectionString("InventarioConnection")
            ?? throw new InvalidOperationException(
                "InventarioConnection no configurada."
            );
    }

    // Compatibilidad con los endpoints anteriores.
    public Task<DatabaseSchemaDto> GetSchemaAsync(
        CancellationToken cancellationToken = default)
    {
        return GetSchemaAsync(
            "inventario",
            cancellationToken
        );
    }

    // Recuperación dinámica del esquema.
    public async Task<DatabaseSchemaDto> GetSchemaAsync(
        string domain,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar el dominio.
        var definition = KnowledgeRegistry.Get(domain);

        // 2. Preparar la estructura del resultado.
        var view = new ViewSchemaDto
        {
            Schema = definition.Schema,
            Name = definition.View,
            Columns = new List<ColumnSchemaDto>()
        };

        // 3. Consulta fija de metadatos.
        const string sql = """
            SELECT
                c.name AS ColumnName,
                t.name AS DataType,
                c.is_nullable AS IsNullable
            FROM sys.views v
            INNER JOIN sys.schemas s
                ON v.schema_id = s.schema_id
            INNER JOIN sys.columns c
                ON v.object_id = c.object_id
            INNER JOIN sys.types t
                ON c.user_type_id = t.user_type_id
            WHERE s.name = @schema
              AND v.name = @view
            ORDER BY c.column_id;
            """;

        // 4. Abrir conexión.
        await using var connection =
            new SqlConnection(_connectionString);

        await connection.OpenAsync(cancellationToken);

        await using var command =
            new SqlCommand(sql, connection);

        command.CommandTimeout = 10;

        // 5. Parámetros controlados por el registro.
        command.Parameters.Add(
            "@schema",
            SqlDbType.NVarChar,
            128
        ).Value = definition.Schema;

        command.Parameters.Add(
            "@view",
            SqlDbType.NVarChar,
            128
        ).Value = definition.View;

        // 6. Recuperar columnas.
        await using var reader =
            await command.ExecuteReaderAsync(
                cancellationToken
            );

        while (await reader.ReadAsync(cancellationToken))
        {
            string columnName = reader.GetString(0);

            if (!definition.AllowedColumns.Contains(
                columnName,
                StringComparer.Ordinal))
            {
                continue;
            }

            view.Columns.Add(new ColumnSchemaDto
            {
                Name = columnName,
                DataType = reader.GetString(1),
                IsNullable = reader.GetBoolean(2)
            });
        }

        if (view.Columns.Count != definition.AllowedColumns.Count)
        {
            throw new InvalidOperationException(
                "El esquema SQL no coincide con la política " +
                $"del dominio {definition.Id}."
            );
        }

        // 7. Comprobar que encontramos la vista.
        if (view.Columns.Count == 0)
        {
            throw new InvalidOperationException(
                $"No se encontraron metadatos de " +
                $"{definition.Schema}.{definition.View}."
            );
        }

        // 8. Devolver el esquema autorizado.
        return new DatabaseSchemaDto
        {
            Dialect = "T-SQL",
            Views = new List<ViewSchemaDto>
            {
                view
            }
        };
    }
}