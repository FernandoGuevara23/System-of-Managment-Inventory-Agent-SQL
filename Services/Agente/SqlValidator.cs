using Microsoft.SqlServer.TransactSql.ScriptDom;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TRG2._0_VNET.Services.Agente;

public class SqlValidator
{
    private const int MaxSqlLength = 4000;
    private const int MaxRows = 100;
    private const int MaxParameters = 20;

    private const string ParameterPattern =
        @"@[A-Za-z_][A-Za-z0-9_]{0,63}";

    private const RegexOptions PatternOptions =
        RegexOptions.IgnoreCase |
        RegexOptions.CultureInvariant;

    private static readonly TimeSpan PatternTimeout =
        TimeSpan.FromMilliseconds(250);



    public (bool IsValid, string Message) Validate(
        string? sql,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        return Validate(
            "inventario",
            sql,
            parameters
        );
    }



    public (bool IsValid, string Message) Validate(
        string domain,
        string? sql,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        // 1. Validar dominio.

        if (!KnowledgeRegistry.Exists(domain))
        {
            return (false, "Dominio no autorizado.");
        }

        return ValidateDefinition(
            KnowledgeRegistry.Get(domain), sql, parameters);
    }

    // Solo prueba estructural del dominio preparado.
    // No concede autorización, no abre conexiones y no ejecuta SQL.
    // Invocar únicamente desde pruebas internas con SQL fijo.
    internal (bool IsValid, string Message) ValidateRelationalForTest(
        string? sql,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        const string domain = "movimientos_equipos";

        if (!KnowledgeRegistry.IsRegistered(domain))
            return (false, "Dominio relacional no registrado.");

        return ValidateDefinition(
            KnowledgeRegistry.GetRegisteredDefinition(domain),
            sql,
            parameters
        );
    }

    // Núcleo común: exactamente las mismas validaciones para
    // consultas habilitadas y para pruebas estructurales.
    private (bool IsValid, string Message) ValidateDefinition(
        KnowledgeRegistry.DomainDefinition definition,
        string? sql,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        // 2. Validar entrada.

        if (string.IsNullOrWhiteSpace(sql))
            return (false, "Consulta vacía.");

        if (sql.Length > MaxSqlLength)
            return (false, "Consulta demasiado extensa.");

        if (parameters is null ||
            parameters.Count > MaxParameters)
        {
            return (false, "Parámetros inválidos.");
        }

        // 3. Analizar sintaxis mediante ScriptDom.

        var parser = new TSql160Parser(true);

        using var reader = new StringReader(sql);

        var fragment = parser.Parse(
            reader,
            out var errors
        );

        if (errors.Count > 0)
            return (false, "Sintaxis SQL inválida.");

        // 4. Permitir un único lote.

        if (fragment is not TSqlScript script ||
            script.Batches.Count != 1)
        {
            return (false, "Solo se permite un lote SQL.");
        }

        var statements = script.Batches[0].Statements;

        // 5. Permitir una única instrucción SELECT.

        if (statements.Count != 1 ||
            statements[0] is not SelectStatement select)
        {
            return (false, "Solo se permite SELECT.");
        }

        // 6. Bloquear SELECT INTO y CTE.

        if (select.Into is not null ||
            select.WithCtesAndXmlNamespaces is not null)
        {
            return (false, "Estructura SQL no autorizada.");
        }

        // 7. Permitir una consulta simple.

        if (select.QueryExpression
            is not QuerySpecification query)
        {
            return (false, "Tipo de consulta no permitido.");
        }

        // 8. Bloquear SELECT *.

        if (query.SelectElements.Any(
            element => element is not SelectScalarExpression))
        {
            return (false, "Las columnas deben ser explícitas.");
        }

        // 9. Comprobar la fuente de datos.

        var sources = query.FromClause?.TableReferences;

        if (sources is null ||
            sources.Count != 1 ||
            sources[0] is not NamedTableReference table)
        {
            return (false, "Solo se permite una vista.");
        }

        var identifiers = table.SchemaObject.Identifiers;

        // 10. Validar esquema y vista del dominio.

        if (identifiers.Count != 2 ||
            identifiers[0].Value != definition.Schema ||
            identifiers[1].Value != definition.View)
        {
            return (false,
                $"Vista no autorizada para {definition.Id}.");
        }

        if (table.TableHints.Count > 0 ||
            table.Alias is not null)
        {
            return (false, "Alias o table hints no permitidos.");
        }

        // 11. Validar la gramática permitida.

        var grammarResult = ValidateGrammar(
            definition,
            sql
        );

        if (!grammarResult.IsValid)
            return grammarResult;

        // 12. Identificar parámetros utilizados.

        var usedParameters = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var token in fragment.ScriptTokenStream)
        {
            if (token.TokenType == TSqlTokenType.Variable)
            {
                usedParameters.Add(token.Text);
            }
        }

        // 13. Comprobar parámetros recibidos.

        var suppliedParameters = new HashSet<string>(
            parameters.Keys,
            StringComparer.OrdinalIgnoreCase
        );

        if (suppliedParameters.Count != parameters.Count ||
      !usedParameters.SetEquals(suppliedParameters))
        {
            Console.WriteLine(
                "========== ERROR DE PARÁMETROS =========="
            );

            Console.WriteLine($"SQL: {sql}");

            Console.WriteLine(
                $"Parámetros utilizados en SQL: " +
                $"{string.Join(", ", usedParameters)}"
            );

            Console.WriteLine(
                $"Parámetros recibidos de Groq: " +
                $"{string.Join(", ", suppliedParameters)}"
            );

            Console.WriteLine(
                $"Parámetros faltantes: " +
                $"{string.Join(", ", usedParameters.Except(
                    suppliedParameters,
                    StringComparer.OrdinalIgnoreCase))}"
            );

            Console.WriteLine(
                $"Parámetros adicionales: " +
                $"{string.Join(", ", suppliedParameters.Except(
                    usedParameters,
                    StringComparer.OrdinalIgnoreCase))}"
            );

            Console.WriteLine(
                "========================================="
            );

            return (false, "Los parámetros SQL no coinciden.");
        }

        // 14. Validar tipos básicos de parámetros.

        foreach (var parameter in parameters)
        {
            var value = parameter.Value;

            bool valid = value.ValueKind switch
            {
                JsonValueKind.String =>
                    value.GetString()!.Length <= 200,

                JsonValueKind.Number =>
                    value.TryGetInt32(out _),

                _ => false
            };

            if (!valid)
            {
                return (false,
                    "Tipo o tamaño de parámetro no autorizado.");
            }
        }

        // 15. Validar la política temporal sobre el AST.
        var temporalResult = ValidateTemporalPolicy(
            definition.Id,
            query,
            parameters
        );

        if (!temporalResult.IsValid)
            return temporalResult;

        // 16. Aplicar política relacional, antes de autorizar el SQL.
        if (definition.Id == "movimientos_equipos")
        {
            var relationalResult = ValidateRelationalPolicy(
                fragment, query, parameters);

            if (!relationalResult.IsValid)
                return relationalResult;
        }

        return (
            true,
            $"Consulta aceptada para el dominio {definition.Id}."
        );
    }

    // ================================================
    // POLÍTICA TEMPORAL (ScriptDom)
    // ================================================
    private static (bool IsValid, string Message)
        ValidateTemporalPolicy(
            string domain,
            QuerySpecification query,
            IReadOnlyDictionary<string, JsonElement> parameters)
    {
        const string fromName = "@desde";
        const string toName = "@hasta";

        // Los nombres de las columnas son parte de la política,
        // no los selecciona ni los modifica la IA.
        string? temporalColumn = domain switch
        {
            "inventario" => "Fecha_Creacion",
            "movimientos" => "Fecha",
            "movimientos_equipos" => "Fecha",
            _ => null
        };

        // El paso 13 ya verificó que los nombres recibidos
        // coincidan con los utilizados en SQL, sin duplicados.
        bool hasFrom = false;
        bool hasTo = false;
        JsonElement fromValue = default;
        JsonElement toValue = default;

        foreach (var parameter in parameters)
        {
            if (SameName(parameter.Key, fromName))
            {
                hasFrom = true;
                fromValue = parameter.Value;
            }
            else if (SameName(parameter.Key, toName))
            {
                hasTo = true;
                toValue = parameter.Value;
            }
        }

        bool hasRange = hasFrom || hasTo;

        if (hasRange)
        {
            if (temporalColumn is null)
            {
                return (false,
                    "El dominio no admite intervalos temporales.");
            }

            if (!hasFrom || !hasTo)
            {
                return (false,
                    "El intervalo requiere @desde y @hasta.");
            }

            if (!TryReadTemporalDate(fromValue, out var from) ||
                !TryReadTemporalDate(toValue, out var to))
            {
                return (false,
                    "Fecha inválida. Utiliza yyyy-MM-dd " +
                    "dentro del rango de SQL Server datetime.");
            }

            if (from >= to)
            {
                return (false,
                    "@desde debe ser anterior a @hasta.");
            }
        }

        // Si un futuro dominio no tiene columna temporal y
        // tampoco usa los parámetros reservados, no se altera
        // su validación convencional.
        if (temporalColumn is null)
            return (true, "Sin política temporal aplicable.");

        var condition = query.WhereClause?.SearchCondition;

        if (condition is null)
        {
            return hasRange
                ? (false, "El intervalo requiere un WHERE.")
                : (true, "Sin filtros temporales.");
        }

        int fromCount = 0;
        int toCount = 0;
        bool hasOr = false;

        // Recorrer todas las condiciones WHERE del AST existente.
        var pending = new Stack<BooleanExpression>();
        pending.Push(condition);

        while (pending.Count > 0)
        {
            var predicate = pending.Pop();

            if (predicate is BooleanBinaryExpression binary)
            {
                if (binary.BinaryExpressionType ==
                    BooleanBinaryExpressionType.Or)
                {
                    hasOr = true;
                }

                pending.Push(binary.FirstExpression);
                pending.Push(binary.SecondExpression);
                continue;
            }

            // Detecta referencias aunque se encuentren en LIKE,
            // IN, IS NULL u otras expresiones permitidas.
            var references = new TemporalReferencesVisitor(
                temporalColumn
            );

            predicate.Accept(references);

            if (!references.UsesTemporalColumn &&
                !references.UsesRangeParameter)
            {
                // Los filtros convencionales conservan sus reglas.
                continue;
            }

            // IS NULL / IS NOT NULL sobre una fecha continúa siendo
            // una prueba de nulidad, no un intervalo temporal.
            if (predicate is BooleanIsNullExpression &&
                !references.UsesRangeParameter)
            {
                continue;
            }

            // Todo otro filtro de fecha debe respetar el intervalo
            // tipado. No se permiten nombres alternativos para
            // eludir la política, ni fechas sobre otras columnas.
            if (!hasRange ||
                predicate is not BooleanComparisonExpression comparison ||
                !IsExactColumn(comparison.FirstExpression, temporalColumn) ||
                comparison.SecondExpression is not VariableReference variable)
            {
                return (false,
                    $"Solo se permiten intervalos sobre {temporalColumn} " +
                    "con @desde y @hasta.");
            }

            if (SameName(variable.Name, fromName) &&
                comparison.ComparisonType ==
                    BooleanComparisonType.GreaterThanOrEqualTo)
            {
                fromCount++;
            }
            else if (SameName(variable.Name, toName) &&
                comparison.ComparisonType == BooleanComparisonType.LessThan)
            {
                toCount++;
            }
            else
            {
                return (false,
                    "Intervalo inválido. Utiliza >= @desde y < @hasta.");
            }
        }

        if (!hasRange)
            return (true, "Sin intervalo temporal.");

        // Política conservadora: un OR podría permitir que una
        // rama omita los límites de fecha. Por ahora se rechaza
        // cualquier OR cuando existe un intervalo.
        if (hasOr)
        {
            return (false,
                "No se permite OR en consultas con intervalo temporal.");
        }

        if (fromCount != 1 || toCount != 1)
        {
            return (false,
                "Cada límite temporal debe aparecer exactamente una vez.");
        }

        return (true, "Política temporal autorizada.");
    }

    private static bool SameName(string? actual, string expected)
    {
        return string.Equals(
            actual,
            expected,
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static bool IsExactColumn(
        ScalarExpression expression,
        string expected)
    {
        return expression is ColumnReferenceExpression column &&
            column.MultiPartIdentifier is { } identifier &&
            identifier.Identifiers.Count == 1 &&
            SameName(identifier.Identifiers[0].Value, expected);
    }

    private static bool TryReadTemporalDate(
        JsonElement value,
        out DateOnly date)
    {
        date = default;

        return value.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(
                value.GetString(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date
            ) &&
            date >= new DateOnly(1753, 1, 1);
    }

    private sealed class TemporalReferencesVisitor : TSqlFragmentVisitor
    {
        private readonly string _temporalColumn;

        public bool UsesTemporalColumn { get; private set; }
        public bool UsesRangeParameter { get; private set; }

        public TemporalReferencesVisitor(string temporalColumn)
        {
            _temporalColumn = temporalColumn;
        }

        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            var identifiers = node.MultiPartIdentifier?.Identifiers;

            if (identifiers is not null &&
                identifiers.Count > 0 &&
                SameName(identifiers[identifiers.Count - 1].Value,
                    _temporalColumn))
            {
                UsesTemporalColumn = true;
            }
        }

        public override void ExplicitVisit(VariableReference node)
        {
            if (SameName(node.Name, "@desde") || SameName(node.Name, "@hasta"))
                UsesRangeParameter = true;
        }
    }

    // ================================================
    // POLÍTICA RELACIONAL (ScriptDom)
    // ================================================

    private const string ExistsColumn = "Existe_En_Inventario";
    private const string ExistsParameter = "@existe";

    // Columnas que dependen de la coincidencia con inventario actual.
    private static readonly HashSet<string> CurrentAttributeColumns =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Marca_Actual",
            "Modelo_Actual",
            "Tipo_Equipo_Actual",
            "Estado_Actual",
            "Proyecto_Actual"
        };

    private static (bool IsValid, string Message) ValidateRelationalPolicy(
        TSqlFragment fragment,
        QuerySpecification query,
        IReadOnlyDictionary<string, JsonElement> parameters)
    {
        // Inspeccionar TODO el SELECT: proyección, WHERE, GROUP BY
        // y ORDER BY. No basta con revisar únicamente el WHERE.
        var references = new RelationalReferencesVisitor();
        fragment.Accept(references);

        bool hasFlagParameter = false;
        JsonElement flag = default;

        foreach (var parameter in parameters)
        {
            if (SameName(parameter.Key, ExistsParameter))
            {
                hasFlagParameter = true;
                flag = parameter.Value;
                break;
            }
        }

        int existsCount = 0;
        bool hasOr = false;

        var condition = query.WhereClause?.SearchCondition;

        if (condition is not null)
        {
            var pending = new Stack<BooleanExpression>();
            pending.Push(condition);

            while (pending.Count > 0)
            {
                var predicate = pending.Pop();

                if (predicate is BooleanBinaryExpression binary)
                {
                    if (binary.BinaryExpressionType ==
                        BooleanBinaryExpressionType.Or)
                    {
                        hasOr = true;
                    }

                    pending.Push(binary.FirstExpression);
                    pending.Push(binary.SecondExpression);
                    continue;
                }

                var predicateReferences = new RelationalReferencesVisitor();
                predicate.Accept(predicateReferences);

                if (!predicateReferences.UsesExistsColumn &&
                    !predicateReferences.UsesExistsParameter)
                {
                    continue;
                }

                // No permitir LIKE, IN, IS NULL, <> o el parámetro
                // reservado sobre otra columna. La única forma de
                // filtrar coincidencia es una igualdad parametrizada.
                if (predicate is not BooleanComparisonExpression comparison ||
                    comparison.ComparisonType != BooleanComparisonType.Equals ||
                    !IsExactColumn(comparison.FirstExpression, ExistsColumn) ||
                    comparison.SecondExpression is not VariableReference variable ||
                    !SameName(variable.Name, ExistsParameter))
                {
                    return (false,
                        "La coincidencia debe filtrarse con " +
                        "Existe_En_Inventario = @existe.");
                }

                existsCount++;
            }
        }

        if (existsCount > 1)
        {
            return (false,
                "El filtro Existe_En_Inventario debe aparecer una sola vez.");
        }

        // También se permite agrupar o proyectar Existe_En_Inventario
        // sin filtrar, para distinguir movimientos con/sin coincidencia.
        if (existsCount == 0)
        {
            if (hasFlagParameter || references.UsesExistsParameter)
                return (false, "Parámetro @existe usado fuera del filtro autorizado.");

            if (references.UsesCurrentAttribute)
            {
                return (false,
                    "Consultar atributos actuales requiere " +
                    "Existe_En_Inventario = @existe con valor entero 1.");
            }

            return (true, "Política relacional autorizada sin filtro de coincidencia.");
        }

        // Los datos convencionales podrían usar cadenas, pero la bandera
        // de coincidencia debe ser un número entero JSON, 0 o 1.
        if (!hasFlagParameter ||
            flag.ValueKind != JsonValueKind.Number ||
            !flag.TryGetInt32(out int existsValue) ||
            (existsValue != 0 && existsValue != 1))
        {
            return (false, "@existe debe ser un entero 0 o 1.");
        }

        // Un OR podría omitir la condición de coincidencia.
        if (hasOr)
        {
            return (false,
                "No se permite OR con el filtro de coincidencia de inventario.");
        }

        // Los atributos actuales no describen movimientos sin
        // coincidencia (todos sus atributos actuales son NULL).
        if (references.UsesCurrentAttribute && existsValue != 1)
        {
            return (false,
                "Los atributos actuales requieren @existe = 1.");
        }

        return (true, "Política relacional autorizada.");
    }

    private sealed class RelationalReferencesVisitor : TSqlFragmentVisitor
    {
        public bool UsesCurrentAttribute { get; private set; }
        public bool UsesExistsColumn { get; private set; }
        public bool UsesExistsParameter { get; private set; }

        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            var identifiers = node.MultiPartIdentifier?.Identifiers;

            if (identifiers is null || identifiers.Count == 0)
                return;

            string name = identifiers[identifiers.Count - 1].Value;

            if (CurrentAttributeColumns.Contains(name))
                UsesCurrentAttribute = true;

            if (SameName(name, ExistsColumn))
                UsesExistsColumn = true;
        }

        public override void ExplicitVisit(VariableReference node)
        {
            if (SameName(node.Name, ExistsParameter))
                UsesExistsParameter = true;
        }
    }

    // ================================================
    // GRAMÁTICA SQL RESTRINGIDA
    // ================================================

    private static (bool IsValid, string Message) ValidateGrammar(
        KnowledgeRegistry.DomainDefinition definition,
        string sql)
    {
        // Construir expresión de columnas autorizadas.
        // Los nombres deben coincidir exactamente.

        string columns = string.Join(
            "|",
            definition.AllowedColumns.Select(Regex.Escape)
        );

        string column = $"(?-i:(?:{columns}))";

        string alias =
            @"(?:Total|Cantidad|TotalEquipos|Total_Equipos)";

        string parameter = ParameterPattern;

        // Funciones de agregación autorizadas.

        string count =
            $@"COUNT\s*\(\s*(?:\*|(?:DISTINCT\s+)?{column})\s*\)";

        string aggregate =
            $@"{count}(?:\s+AS\s+{alias})?";

        // Proyecciones SELECT.

        string projection =
            $@"(?:{column}|{aggregate})";

        string projectionList =
            $@"{projection}(?:\s*,\s*{projection})*";

        // Filtros parametrizados.

        string comparison =
            $@"(?:=|<>|!=|<=|>=|<|>)\s*{parameter}";

        string like =
            $@"(?:NOT\s+)?LIKE\s+{parameter}";

        string inList =
            $@"(?:NOT\s+)?IN\s*\(\s*{parameter}" +
            $@"(?:\s*,\s*{parameter})*\s*\)";

        string nullCheck =
            @"IS\s+(?:NOT\s+)?NULL";

        string condition =
            $@"{column}\s*(?:{comparison}|{like}|{inList}|{nullCheck})";

        // Permitir 0 y 1 para asignación de empleados.

        if (definition.Id == "inventario")
        {
            condition =
                $@"(?:{condition}|" +
                @"(?-i:Tiene_Empleado_Asignado)\s*=\s*[01])";
        }

        string where =
            $@"{condition}(?:\s+(?:AND|OR)\s+{condition})*";

        // Agrupaciones.

        string groupBy =
            $@"{column}(?:\s*,\s*{column})*";

        // Ordenamiento.

        string orderItem =
            $@"(?:{column}|{alias})(?:\s+(?:ASC|DESC))?";

        string orderBy =
            $@"{orderItem}(?:\s*,\s*{orderItem})*";

        // Nombre exacto de la vista.

        string view =
            $@"(?-i:{Regex.Escape(definition.Schema)}" +
            $@"\s*\.\s*{Regex.Escape(definition.View)})";

        // TOP con o sin paréntesis.

        string top =
            @"TOP(?:\s*\(\s*(?<top>[0-9]{1,3})\s*\)" +
            @"|\s+(?<top>[0-9]{1,3}))\s+";

        // Paginación limitada.

        string offset =
            @"\s+OFFSET\s+(?<offset>[0-9]{1,5})\s+ROWS?" +
            @"\s+FETCH\s+NEXT\s+(?<fetch>[0-9]{1,3})" +
            @"\s+ROWS?\s+ONLY";

        // Gramática completa de una consulta autorizada.

        string pattern =
            @"\A\s*SELECT\s+(?:DISTINCT\s+)?" +
            $@"(?:{top})?" +
            $@"(?<projection>{projectionList})" +
            $@"\s+FROM\s+{view}" +
            $@"(?:\s+WHERE\s+{where})?" +
            $@"(?:\s+GROUP\s+BY\s+(?<group>{groupBy}))?" +
            $@"(?:\s+ORDER\s+BY\s+{orderBy}(?:{offset})?)?" +
            @"\s*;?\s*\z";

        try
        {
            var match = Regex.Match(
                sql,
                pattern,
                PatternOptions,
                PatternTimeout
            );

            if (!match.Success)
            {
                return (false,
                    "La consulta contiene elementos no autorizados.");
            }

            bool hasTop = match.Groups["top"].Success;
            bool hasFetch = match.Groups["fetch"].Success;

            // Validar TOP.

            if (hasTop &&
                (!int.TryParse(
                    match.Groups["top"].Value,
                    out int topValue) ||
                 topValue < 1 ||
                 topValue > MaxRows))
            {
                return (false, "TOP debe estar entre 1 y 100.");
            }

            // Validar FETCH.

            if (hasFetch &&
                (!int.TryParse(
                    match.Groups["fetch"].Value,
                    out int fetchValue) ||
                 fetchValue < 1 ||
                 fetchValue > MaxRows))
            {
                return (false, "FETCH debe estar entre 1 y 100.");
            }

            // Validar OFFSET.

            if (match.Groups["offset"].Success &&
                (!int.TryParse(
                    match.Groups["offset"].Value,
                    out int offsetValue) ||
                 offsetValue > 10000))
            {
                return (false, "OFFSET fuera del límite.");
            }

            if (hasTop && hasFetch)
            {
                return (false,
                    "No se permite combinar TOP con FETCH.");
            }

            // Identificar conteos de un único resultado.

            bool scalarCount =
                !match.Groups["group"].Success &&
                Regex.IsMatch(
                    match.Groups["projection"].Value,
                    $@"\A{aggregate}\z",
                    PatternOptions,
                    PatternTimeout
                );

            // Los listados y agrupaciones necesitan límite.

            if (!scalarCount && !hasTop && !hasFetch)
            {
                return (false,
                    "Los listados requieren un límite de filas.");
            }

            return (true, "Gramática SQL autorizada.");
        }
        catch (RegexMatchTimeoutException)
        {
            return (false,
                "Se excedió el tiempo de validación.");
        }
    }
}