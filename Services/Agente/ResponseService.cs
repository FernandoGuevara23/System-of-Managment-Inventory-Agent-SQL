using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Globalization;
using System.Text.Json;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class ResponseService
{
    private static readonly CultureInfo Culture =
        CultureInfo.GetCultureInfo("es-MX");

    // Compatibilidad con el método anterior.
    public string BuildResponse(QueryResultDto result)
    {
        return BuildGenericResponse(result);
    }

    // Generación de respuestas con contexto SQL.
    public string BuildResponse(
        string domain,
        SqlGenerationDto generation,
        QueryResultDto result)
    {
        if (string.IsNullOrWhiteSpace(generation.Sql))
            return BuildGenericResponse(result);

        // 1. Analizar el SQL previamente validado.
        var parser = new TSql160Parser(true);

        using var reader = new StringReader(generation.Sql);

        var fragment = parser.Parse(reader, out var errors);

        if (errors.Count > 0 ||
            fragment is not TSqlScript script ||
            script.Batches.Count != 1 ||
            script.Batches[0].Statements.Count != 1 ||
            script.Batches[0].Statements[0] is not SelectStatement select ||
            select.QueryExpression is not QuerySpecification query)
        {
            return BuildGenericResponse(result);
        }

        // 2. Separar el intervalo de los demás filtros.
        // Se utiliza el valor efectivo de los parámetros ejecutados,
        // nunca el texto de la pregunta o la explicación del modelo.
        var temporal = ExtractTemporalFilter(
            domain,
            query.WhereClause?.SearchCondition,
            generation.Parameters
        );

        string GenericWithPeriod()
        {
            string message = BuildGenericResponse(result);

            // Para una sola fila de agrupación, preservar la diferencia
            // entre filas devueltas y el total de movimientos.
            if (domain == "movimientos_equipos" &&
                !result.Truncated &&
                result.Rows.Count == 1 &&
                result.Columns.Count > 1)
            {
                message = "Se muestra 1 fila de resultados. " +
                          "Puedes consultar el detalle en la tabla.";
            }

            if (temporal is not null)
            {
                message += $" Periodo consultado: " +
                    $"{FormatPeriod(temporal.From, temporal.ToExclusive)}.";
            }

            // La política relacional exige coincidencia actual = 1
            // cuando se proyecta Proyecto_Actual.
            if (domain == "movimientos_equipos")
            {
                if (ContainsNullCurrentProject(result))
                {
                    message += " Un proyecto actual sin valor indica " +
                        "que no hay un proyecto actual registrado.";
                }

                if (result.Columns.Any(name => string.Equals(
                    name, "Existe_En_Inventario", StringComparison.OrdinalIgnoreCase)))
                {
                    message += " En Existe_En_Inventario, 0 significa sin " +
                        "coincidencia actual y 1 significa con coincidencia actual.";
                }
            }

            return message;
        }

        // 3. Comprobar si tenemos un resultado escalar.
        if (result.Truncated ||
            result.Rows.Count != 1 ||
            result.Columns.Count != 1 ||
            result.Rows[0].Length != 1 ||
            result.Rows[0][0] is not int total ||
            total < 0)
        {
            return GenericWithPeriod();
        }

        // 4. Identificar un conteo sin agrupaciones.
        if (query.GroupByClause is not null ||
            query.SelectElements.Count != 1 ||
            query.SelectElements[0] is not SelectScalarExpression scalar ||
            scalar.Expression is not FunctionCall function ||
            !function.FunctionName.Value.Equals(
                "COUNT", StringComparison.OrdinalIgnoreCase) ||
            function.Parameters.Count != 1 ||
            function.Parameters[0] is not ColumnReferenceExpression column)
        {
            return GenericWithPeriod();
        }

        string number = total.ToString("N0", Culture);

        // 5. Determinar qué entidad se está contando.
        string entity;

        bool distinctMovementEquipment =
            function.UniqueRowFilter == UniqueRowFilter.Distinct &&
            (domain == "movimientos" || domain == "movimientos_equipos") &&
            GetColumnName(column) == "Service_Tag";

        if (distinctMovementEquipment)
        {
            entity = total == 1
                ? "equipo distinto con movimientos registrados"
                : "equipos distintos con movimientos registrados";
        }
        else if (column.ColumnType == ColumnType.Wildcard)
        {
            entity = domain switch
            {
                "inventario" => total == 1 ? "equipo" : "equipos",
                "movimientos" => total == 1 ? "movimiento" : "movimientos",
                "movimientos_equipos" => total == 1 ? "movimiento" : "movimientos",
                _ => total == 1 ? "registro" : "registros"
            };
        }
        else
        {
            // No confundir COUNT(columna) con COUNT(*).
            return GenericWithPeriod();
        }

        // 6. El dominio relacional debe distinguir filas de movimiento,
        // equipos distintos y atributos actuales, con o sin intervalo.
        if (domain == "movimientos_equipos")
        {
            return BuildRelationalCountResponse(
                total,
                number,
                entity,
                distinctMovementEquipment,
                temporal,
                query.WhereClause?.SearchCondition,
                generation.Parameters
            );
        }

        // Respuesta temporal de los dominios anteriores.
        if (temporal is not null)
        {
            return BuildTemporalCountResponse(
                domain,
                total,
                number,
                entity,
                distinctMovementEquipment,
                temporal,
                generation.Parameters
            );
        }

        // 7. Respuestas convencionales (comportamiento anterior).
        if (query.WhereClause is null)
        {
            return $"Hay {number} {entity}.";
        }

        var filters = DescribeFilter(
            query.WhereClause.SearchCondition,
            generation.Parameters
        );

        if (string.IsNullOrWhiteSpace(filters))
        {
            return $"Hay {number} {entity} " +
                   "que cumplen los filtros de la consulta.";
        }

        return $"Hay {number} {entity} {filters}.";
    }

    // ==============================================
    // RESPUESTAS DEL DOMINIO RELACIONAL
    // ==============================================

    private static string BuildRelationalCountResponse(
        int total,
        string number,
        string entity,
        bool countDistinctEquipment,
        TemporalFilter? temporal,
        BooleanExpression? whereCondition,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        string? period = temporal is null
            ? null
            : CapitalizeFirst(
                FormatPeriod(temporal.From, temporal.ToExclusive));

        string registerVerb = total == 1 ? "se registró" : "se registraron";
        string identifyVerb = total == 1 ? "se identificó" : "se identificaron";

        string Start(bool distinct)
        {
            return period is null
                ? "Hay"
                : $"{period} {(distinct ? identifyVerb : registerVerb)}";
        }

        string Fallback()
        {
            string verb = total == 1 ? "cumple" : "cumplen";
            return $"{Start(countDistinctEquipment)} {number} {entity} " +
                   $"que {verb} los filtros de la consulta.";
        }

        // Si el intervalo es válido, sus dos condiciones ya fueron
        // retiradas. Si no existe intervalo, recorrer todo el WHERE.
        IReadOnlyList<BooleanExpression> filters;

        if (temporal is not null)
        {
            filters = temporal.OtherFilters;
        }
        else
        {
            var leaves = FlattenAnd(whereCondition);

            if (leaves is null)
                return Fallback();

            filters = leaves;
        }

        int? exists = null;
        bool reassignment = false;

        var currentFilters = new List<string>();
        var movementFilters = new List<string>();

        foreach (var filter in filters)
        {
            if (TryDescribeExistence(filter, parameters, out var flag))
            {
                // Política normal: exactamente un filtro de coincidencia.
                if (exists.HasValue)
                    return Fallback();

                exists = flag;
                continue;
            }

            if (IsReassignmentFilter(filter, parameters))
            {
                reassignment = true;
                continue;
            }

            var current = DescribeCurrentAttribute(filter, parameters);

            if (current is not null)
            {
                currentFilters.Add(current);
                continue;
            }

            var movement = DescribeFilter(filter, parameters);

            if (string.IsNullOrWhiteSpace(movement))
                return Fallback();

            movementFilters.Add(movement);
        }

        // La descripción de atributos actuales únicamente es válida
        // cuando está garantizada la coincidencia con Inventario.
        if (currentFilters.Count > 0 && exists != 1)
            return Fallback();

        string scope = currentFilters.Count > 0
            ? " " + string.Join(" y ", currentFilters)
            : exists switch
            {
                1 => " del inventario actual",
                0 => " sin coincidencia en el inventario actual",
                _ => string.Empty
            };

        string other = movementFilters.Count > 0
            ? " " + string.Join(" y ", movementFilters)
            : string.Empty;

        if (countDistinctEquipment)
        {
            string equipment = total == 1 ? "equipo distinto" : "equipos distintos";

            string events = reassignment
                ? "movimientos de reasignación"
                : "movimientos registrados";

            return $"{Start(true)} {number} {equipment}{scope} " +
                   $"con {events}{other}.";
        }

        string noun = reassignment
            ? total == 1 ? "reasignación" : "reasignaciones"
            : total == 1 ? "movimiento" : "movimientos";

        string equipmentScope = string.IsNullOrEmpty(scope)
            ? string.Empty
            : (total == 1 ? " de un equipo" : " de equipos") + scope;

        return $"{Start(false)} {number} {noun}{other}{equipmentScope}.";
    }

    private static List<BooleanExpression>? FlattenAnd(
        BooleanExpression? condition)
    {
        var leaves = new List<BooleanExpression>();

        if (condition is null)
            return leaves;

        var pending = new Stack<BooleanExpression>();
        pending.Push(condition);

        while (pending.Count > 0)
        {
            var current = pending.Pop();

            if (current is BooleanBinaryExpression binary)
            {
                if (binary.BinaryExpressionType != BooleanBinaryExpressionType.And)
                    return null;

                pending.Push(binary.SecondExpression);
                pending.Push(binary.FirstExpression);
                continue;
            }

            leaves.Add(current);
        }

        return leaves;
    }

    private static bool TryDescribeExistence(
        BooleanExpression expression,
        IReadOnlyDictionary<string, JsonElement> parameters,
        out int exists)
    {
        exists = default;

        return expression is BooleanComparisonExpression comparison &&
            comparison.ComparisonType == BooleanComparisonType.Equals &&
            comparison.FirstExpression is ColumnReferenceExpression column &&
            GetColumnName(column) == "Existe_En_Inventario" &&
            comparison.SecondExpression is VariableReference variable &&
            variable.Name.Equals("@existe", StringComparison.OrdinalIgnoreCase) &&
            TryGetParameter(parameters, variable.Name, out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out exists) &&
            (exists == 0 || exists == 1);
    }

    private static string? DescribeCurrentAttribute(
        BooleanExpression expression,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        // IS NULL sobre proyecto actual: no presentar NULL como
        // si fuera el nombre de un proyecto.
        if (expression is BooleanIsNullExpression nullCheck &&
            nullCheck.Expression is ColumnReferenceExpression nullColumn &&
            GetColumnName(nullColumn) == "Proyecto_Actual")
        {
            return nullCheck.IsNot
                ? "con proyecto actual registrado"
                : "sin proyecto actual registrado";
        }

        if (expression is not BooleanComparisonExpression comparison ||
            comparison.ComparisonType != BooleanComparisonType.Equals ||
            comparison.FirstExpression is not ColumnReferenceExpression column)
        {
            return null;
        }

        string? value = GetFilterValue(comparison.SecondExpression, parameters);

        if (value is null)
            return null;

        return GetColumnName(column) switch
        {
            "Marca_Actual" => $"de marca actual {value}",
            "Modelo_Actual" => $"del modelo actual {value}",
            "Tipo_Equipo_Actual" => $"de tipo actual {value}",
            "Estado_Actual" => $"con estado actual {value}",
            "Proyecto_Actual" => $"del proyecto actual {value}",
            _ => null
        };
    }

    private static bool ContainsNullCurrentProject(QueryResultDto result)
    {
        for (int i = 0; i < result.Columns.Count; i++)
        {
            if (!string.Equals(
                result.Columns[i],
                "Proyecto_Actual",
                StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return result.Rows.Any(row => row.Length > i && row[i] is null);
        }

        return false;
    }

    // ==============================================
    // INTERPRETACIÓN DEL INTERVALO TEMPORAL
    // ==============================================

    private sealed record TemporalFilter(
        DateOnly From,
        DateOnly ToExclusive,
        IReadOnlyList<BooleanExpression> OtherFilters
    );

    private static TemporalFilter? ExtractTemporalFilter(
        string domain,
        BooleanExpression? condition,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        string? dateColumn = domain switch
        {
            "inventario" => "Fecha_Creacion",
            "movimientos" => "Fecha",
            "movimientos_equipos" => "Fecha",
            _ => null
        };

        if (dateColumn is null || condition is null ||
            !TryReadDate(parameters, "@desde", out var from) ||
            !TryReadDate(parameters, "@hasta", out var to) ||
            from >= to)
        {
            return null;
        }

        int lowerCount = 0;
        int upperCount = 0;
        var otherFilters = new List<BooleanExpression>();

        // Aplanar el WHERE respetando la lógica AND.
        // No se infiere un periodo de consultas que usen OR.
        var pending = new Stack<BooleanExpression>();
        pending.Push(condition);

        while (pending.Count > 0)
        {
            var predicate = pending.Pop();

            if (predicate is BooleanBinaryExpression binary)
            {
                if (binary.BinaryExpressionType != BooleanBinaryExpressionType.And)
                    return null;

                // Orden de apilado para conservar el orden original.
                pending.Push(binary.SecondExpression);
                pending.Push(binary.FirstExpression);
                continue;
            }

            if (predicate is BooleanComparisonExpression comparison &&
                comparison.FirstExpression is ColumnReferenceExpression column &&
                GetColumnName(column) == dateColumn &&
                comparison.SecondExpression is VariableReference variable)
            {
                if (comparison.ComparisonType ==
                        BooleanComparisonType.GreaterThanOrEqualTo &&
                    variable.Name.Equals("@desde",
                        StringComparison.OrdinalIgnoreCase))
                {
                    lowerCount++;
                    continue;
                }

                if (comparison.ComparisonType == BooleanComparisonType.LessThan &&
                    variable.Name.Equals("@hasta",
                        StringComparison.OrdinalIgnoreCase))
                {
                    upperCount++;
                    continue;
                }

                // No interpretar otra comparación de fecha como
                // si formara parte del intervalo autorizado.
                return null;
            }

            otherFilters.Add(predicate);
        }

        if (lowerCount != 1 || upperCount != 1)
            return null;

        return new TemporalFilter(from, to, otherFilters);
    }

    private static bool TryReadDate(
        IReadOnlyDictionary<string, JsonElement> parameters,
        string parameterName,
        out DateOnly date)
    {
        date = default;

        return TryGetParameter(parameters, parameterName, out var value) &&
            value.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(
                value.GetString(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date
            ) &&
            date >= new DateOnly(1753, 1, 1);
    }

    // SQL utiliza @hasta como límite EXCLUSIVO. Para el usuario
    // mostramos el último día incluido (@hasta - 1 día).
    private static string FormatPeriod(DateOnly from, DateOnly toExclusive)
    {
        var last = toExclusive.AddDays(-1);

        // Día único.
        if (from == last)
        {
            return $"el {FormatDate(from)}";
        }

        // Año calendario completo.
        if (from.Month == 1 && from.Day == 1 &&
            toExclusive.Month == 1 && toExclusive.Day == 1 &&
            toExclusive.Year == from.Year + 1)
        {
            return $"durante {from.Year}";
        }

        // Mes calendario completo.
        int monthDifference =
            (toExclusive.Year - from.Year) * 12 +
            toExclusive.Month - from.Month;

        if (from.Day == 1 && toExclusive.Day == 1 &&
            monthDifference == 1)
        {
            return $"durante {from.ToString("MMMM 'de' yyyy", Culture)}";
        }

        // Intervalo dentro del mismo mes y año.
        if (from.Year == last.Year && from.Month == last.Month)
        {
            return $"del {from.Day} al {FormatDate(last)}";
        }

        // Intervalos entre meses o años, con ambos extremos inequívocos.
        return $"del {FormatDate(from)} al {FormatDate(last)}";
    }

    private static string FormatDate(DateOnly date)
    {
        return date.ToString("d 'de' MMMM 'de' yyyy", Culture);
    }

    private static string CapitalizeFirst(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        return char.ToUpper(value[0], Culture) + value[1..];
    }

    private static string BuildTemporalCountResponse(
        string domain,
        int total,
        string number,
        string entity,
        bool distinctMovementEquipment,
        TemporalFilter temporal,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        string period = FormatPeriod(temporal.From, temporal.ToExclusive);
        string leadingPeriod = CapitalizeFirst(period);
        string registerVerb = total == 1 ? "se registró" : "se registraron";

        string? otherDescription = DescribeOtherFilters(
            temporal.OtherFilters,
            parameters
        );

        string suffix = temporal.OtherFilters.Count == 0
            ? string.Empty
            : string.IsNullOrWhiteSpace(otherDescription)
                ? " que cumplen los demás filtros de la consulta"
                : $" {otherDescription}";

        // Inventario: Fecha_Creacion es alta/registro del equipo.
        // No equivale a conocer su estado histórico; sus otros
        // atributos pertenecen al inventario actual.
        if (domain == "inventario")
        {
            if (temporal.OtherFilters.Count == 0)
            {
                return $"{leadingPeriod} {registerVerb} " +
                       $"{number} {entity} del inventario actual.";
            }

            string registered = total == 1 ? "registrado" : "registrados";

            if (!string.IsNullOrWhiteSpace(otherDescription))
            {
                return $"Hay {number} {entity} {otherDescription} " +
                       $"{registered} {period}.";
            }

            string fulfills = total == 1 ? "cumple" : "cumplen";

            return $"Hay {number} {entity} {registered} {period} " +
                   $"que {fulfills} los demás filtros de la consulta.";
        }

        // No confundir movimientos con equipos diferentes.
        if (distinctMovementEquipment)
        {
            string identifyVerb = total == 1 ? "se identificó" : "se identificaron";

            if (total == 1 && temporal.OtherFilters.Count > 0 &&
                string.IsNullOrWhiteSpace(otherDescription))
            {
                suffix = " que cumple los demás filtros de la consulta";
            }

            return $"{leadingPeriod} {identifyVerb} " +
                   $"{number} {entity}{suffix}.";
        }

        // Caso de negocio: COUNT(*) con Accion = Reasignación,
        // sin otros filtros adicionales. Cuenta reasignaciones,
        // no equipos distintos ni estados históricos.
        if (domain == "movimientos" &&
            temporal.OtherFilters.Count == 1 &&
            IsReassignmentFilter(temporal.OtherFilters[0], parameters))
        {
            string noun = total == 1 ? "reasignación" : "reasignaciones";

            return $"{leadingPeriod} {registerVerb} {number} {noun}.";
        }

        if (total == 1 && temporal.OtherFilters.Count > 0 &&
            string.IsNullOrWhiteSpace(otherDescription))
        {
            suffix = " que cumple los demás filtros de la consulta";
        }

        // En cualquier otro caso, conservar el significado del conteo.
        return $"{leadingPeriod} {registerVerb} {number} {entity}{suffix}.";
    }

    private static bool IsReassignmentFilter(
        BooleanExpression expression,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (expression is not BooleanComparisonExpression comparison ||
            comparison.ComparisonType != BooleanComparisonType.Equals ||
            comparison.FirstExpression is not ColumnReferenceExpression column ||
            GetColumnName(column) != "Accion")
        {
            return false;
        }

        string? value = GetFilterValue(comparison.SecondExpression, parameters);

        return string.Equals(
            value,
            "Reasignación",
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static string? DescribeOtherFilters(
        IReadOnlyList<BooleanExpression> expressions,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (expressions.Count == 0)
            return null;

        var descriptions = new List<string>();

        foreach (var expression in expressions)
        {
            var description = DescribeFilter(expression, parameters);

            // No presentar una descripción parcial como si incluyera
            // todos los filtros ejecutados.
            if (string.IsNullOrWhiteSpace(description))
                return null;

            descriptions.Add(description);
        }

        return string.Join(" y ", descriptions);
    }

    // ==============================================
    // INTERPRETACIÓN DE FILTROS (COMPORTAMIENTO PREVIO)
    // ==============================================

    private static string? DescribeFilter(
        BooleanExpression expression,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (expression is BooleanBinaryExpression binary)
        {
            if (binary.BinaryExpressionType != BooleanBinaryExpressionType.And)
                return null;

            var left = DescribeFilter(binary.FirstExpression, parameters);
            var right = DescribeFilter(binary.SecondExpression, parameters);

            if (left is null || right is null)
                return null;

            return $"{left} y {right}";
        }

        if (expression is not BooleanComparisonExpression comparison ||
            comparison.ComparisonType != BooleanComparisonType.Equals ||
            comparison.FirstExpression is not ColumnReferenceExpression column)
        {
            return null;
        }

        string? columnName = GetColumnName(column);

        string? value = GetFilterValue(comparison.SecondExpression, parameters);

        if (columnName is null || value is null)
            return null;

        return columnName switch
        {
            "Marca" => $"de marca {value}",
            "Modelo" => $"del modelo {value}",
            "Estado" => $"con estado {value}",
            "Tipo_Equipo" => $"de tipo {value}",
            "Categoria" => $"de categoría {value}",
            "Departamento" => $"del departamento {value}",
            "Proyecto" => $"del proyecto {value}",
            "Area" => $"del área {value}",
            "Ubicacion" => $"en la ubicación {value}",
            "Accion" => $"con la acción {value}",
            "Modulo" => $"del módulo {value}",
            "Service_Tag" => $"con Service Tag {value}",

            "Tiene_Empleado_Asignado" when value == "0"
                => "sin empleado asignado",

            "Tiene_Empleado_Asignado" when value == "1"
                => "con empleado asignado",

            _ => null
        };
    }

    private static string? GetColumnName(ColumnReferenceExpression column)
    {
        var identifiers = column.MultiPartIdentifier?.Identifiers;

        if (identifiers is null || identifiers.Count != 1)
            return null;

        return identifiers[0].Value;
    }

    private static bool TryGetParameter(
        IReadOnlyDictionary<string, JsonElement> parameters,
        string name,
        out JsonElement value)
    {
        if (parameters.TryGetValue(name, out value))
            return true;

        // Coincidir con la política de nombres del SqlValidator.
        foreach (var item in parameters)
        {
            if (item.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = item.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? GetFilterValue(
        ScalarExpression expression,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (expression is VariableReference variable &&
            TryGetParameter(parameters, variable.Name, out var value))
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }

        if (expression is IntegerLiteral integer)
            return integer.Value;

        return null;
    }

    private static string BuildGenericResponse(QueryResultDto result)
    {
        if (result.Rows.Count == 0)
        {
            return "No se encontraron resultados " +
                   "para los criterios de la consulta.";
        }

        if (result.Truncated)
        {
            return $"Se muestran los primeros {result.RowCount} " +
                   "resultados. Existen registros adicionales.";
        }

        if (result.Columns.Count == 1 &&
            result.Rows.Count == 1 &&
            result.Rows[0].Length == 1)
        {
            var value = result.Rows[0][0];

            if (value is null)
                return "La consulta no devolvió un valor disponible.";

            return $"El resultado de tu consulta es " +
                   $"{Convert.ToString(value, Culture)}.";
        }

        return $"Se muestran {result.RowCount} filas de resultados. " +
               "Puedes consultar el detalle en la tabla.";
    }
}
