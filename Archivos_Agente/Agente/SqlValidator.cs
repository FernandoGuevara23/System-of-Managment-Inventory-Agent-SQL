using Microsoft.SqlServer.TransactSql.ScriptDom;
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

    // ================================================
    // COMPATIBILIDAD CON EL INVENTARIO EXISTENTE
    // ================================================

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

    // ================================================
    // VALIDACIÓN MULTIDOMINIO
    // ================================================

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

        var definition = KnowledgeRegistry.Get(domain);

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

        return (
            true,
            $"Consulta aceptada para el dominio {definition.Id}."
        );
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