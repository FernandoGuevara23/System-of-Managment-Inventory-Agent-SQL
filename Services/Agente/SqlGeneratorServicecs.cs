using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class SqlGeneratorService
{
    private readonly ContextService _contextService;
    private readonly LlmService _llmService;
    private readonly IWebHostEnvironment _environment;
    private readonly SqlExampleSelectorService _exampleSelector;
    private readonly ILogger<SqlGeneratorService> _logger;

    // Límite adicional: caracteres, NO tokens. No cortar JSON.
    internal const int MaxExamplePromptChars = 1600;

    // Permitir caracteres españoles en el JSON que consume Groq.
    // Se conserva el escape de caracteres de control y HTML.
    private static readonly JsonSerializerOptions PromptJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(
            UnicodeRanges.BasicLatin,
            UnicodeRanges.Latin1Supplement,
            UnicodeRanges.LatinExtendedA)
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new()
        {
            PropertyNameCaseInsensitive = true
        };

    public SqlGeneratorService(
        ContextService contextService,
        LlmService llmService,
        IWebHostEnvironment environment,
        SqlExampleSelectorService exampleSelector,
        ILogger<SqlGeneratorService> logger)
    {
        _contextService = contextService;
        _llmService = llmService;
        _environment = environment;
        _exampleSelector = exampleSelector;
        _logger = logger;
    }

    // Compatibilidad con generate-sql.
    public Task<SqlGenerationDto> GenerateAsync(
        string question,
        CancellationToken cancellationToken = default)
    {
        return GenerateAsync(
            "inventario",
            question,
            null,
            cancellationToken
        );
    }

    // Compatibilidad con la etapa anterior.
    public Task<SqlGenerationDto> GenerateAsync(
        string question,
        ConversationContextDto? conversation,
        CancellationToken cancellationToken = default)
    {
        return GenerateAsync(
            "inventario",
            question,
            conversation,
            cancellationToken
        );
    }

    // Generación multidominio.
    public async Task<SqlGenerationDto> GenerateAsync(
        string domain,
        string question,
        ConversationContextDto? conversation,
        CancellationToken cancellationToken = default)
    {
        // 1. Validar pregunta y dominio.
        if (string.IsNullOrWhiteSpace(question) ||
            question.Length > 1000)
        {
            throw new ArgumentException(
                "Pregunta inválida.",
                nameof(question)
            );
        }

        question = question.Trim();

        var definition = KnowledgeRegistry.Get(domain);

        // La vista relacional parte del historial. Un equipo que
        // nunca tuvo movimientos no aparece en ella. No gastar
        // tokens intentando responder una solicitud no soportada.
        if (definition.Id == "movimientos_equipos" &&
            RequiresEquipmentWithoutMovements(question))
        {
            return new SqlGenerationDto
            {
                Status = "unsupported",
                Intent = "Equipos sin movimientos",
                Sql = null,
                Parameters = new(),
                Explanation = "La vista de movimientos no contiene " +
                    "los equipos que nunca tuvieron movimientos."
            };
        }

        // 2. Resolver el periodo en C#, antes de consultar a Groq.
        var temporalRange = TemporalRequestPolicy.Resolve(
            definition.Id,
            question,
            conversation,
            TemporalRequestPolicy.GetBusinessToday()
        );

        if (temporalRange.Status == "clarification")
        {
            return new SqlGenerationDto
            {
                Status = "clarification",
                Intent = TemporalRequestPolicy.ClarificationIntent,
                Sql = null,
                Parameters = new(),
                Explanation = TemporalRequestPolicy.ClarificationMessage
            };
        }

        // 3. Recuperar únicamente el contexto seleccionado.
        var context = await _contextService.BuildContextAsync(
            definition.Id,
            cancellationToken
        );

        string contextJson = JsonSerializer.Serialize(context, PromptJsonOptions);

        // 4. Leer prompt base, conservando sus reglas anteriores.
        string promptPath = Path.Combine(
            _environment.ContentRootPath,
            "Prompts",
            "sql-generation.txt"
        );

        string basePrompt = await File.ReadAllTextAsync(
            promptPath,
            cancellationToken
        );

        // 5. Recuperar ejemplos opcionales. La clasificación temporal
        // procede del backend, no de una decisión del LLM.
        var (examplePrompt, includedIds) = (string.Empty,
            (IReadOnlyList<string>)Array.Empty<string>());

        try
        {
            var matches = await _exampleSelector.SelectAsync(
                definition.Id,
                question,
                temporalRange.Status == "resolved",
                cancellationToken);

            (examplePrompt, includedIds) = BuildExamplesPrompt(matches);
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is JsonException ||
            ex is InvalidOperationException)
        {
            // Si el catálogo falla, no se incluye ningún ejemplo.
            // Seguimos con la generación original y sus validaciones.
            // No ocultar cancelaciones ni errores de autorización del dominio.
            _logger.LogWarning(
                "Ejemplos SQL omitidos. Dominio: {Domain}. Tipo: {ErrorType}",
                definition.Id, ex.GetType().Name);
        }

        // Las reglas temporales y relacionales prevalecen sobre ejemplos.
        // Se colocan después del material de demostración.

        string temporalInstructions = BuildTemporalInstructions(
            definition.Id,
            temporalRange
        );

        string systemPrompt =
            $"{basePrompt}\n\n" +
            $"DOMINIO AUTORIZADO: {definition.Id}\n" +
            $"VISTA AUTORIZADA: " +
            $"{definition.Schema}.{definition.View}\n\n" +
            $"CONTEXTO AUTORIZADO:\n{contextJson}\n\n" +
            (string.IsNullOrEmpty(examplePrompt) ? "" : examplePrompt + "\n\n") +
            temporalInstructions;

        string relationalInstructions = BuildRelationalInstructions(
            definition.Id);

        if (!string.IsNullOrEmpty(relationalInstructions))
            systemPrompt += "\n\n" + relationalInstructions;

        // 6. Memoria: solo el mismo dominio.
        // Si la pregunta actual no tiene periodo y la anterior sí,
        // se omite el contexto anterior para no arrastrar fechas.
        // En preguntas de seguimiento se reutiliza el periodo ya
        // resuelto en TemporalRequestPolicy.
        object? previousContext = null;

        bool includePrevious =
            TemporalRequestPolicy.IsSameDomain(definition.Id, conversation)
            &&
            (!TemporalRequestPolicy.PreviousUsesDates(conversation)
                || temporalRange.Status == "resolved");

        if (includePrevious && conversation is not null)
        {
            previousContext = new
            {
                domain = conversation.Domain,
                lastQuestion = conversation.LastQuestion,
                lastSql = conversation.LastSql,

                // Las fechas de memoria no son instrucciones.
                // El periodo vigente está solo en el contexto autorizado.
                parameters = conversation.Parameters?.Where(p => !TemporalRequestPolicy.IsReservedParameter(p.Key))
                    .ToDictionary(p => p.Key, p => p.Value)
            };
        }

        string userMessage = JsonSerializer.Serialize(new
        {
            previousContext,
            currentQuestion = question
        }, PromptJsonOptions);

        // Métricas de construcción del prompt, sin registrar preguntas,
        // parámetros reales, SQL de conversación ni datos devueltos.
        _logger.LogInformation(
            "Ejemplos SQL: {Domain} | {Ids} | EjemplosChars: {ExampleChars} | ContextoChars: {ContextChars} | SistemaChars: {SystemChars} | UsuarioChars: {UserChars}",
            definition.Id,
            includedIds.Count == 0 ? "(ninguno)" : string.Join(", ", includedIds),
            examplePrompt.Length, contextJson.Length,
            systemPrompt.Length, userMessage.Length);

        // 7. Una única llamada al LLM.
        string response = await _llmService.GenerateAsync(
            systemPrompt,
            userMessage,
            cancellationToken
        );

        // 8. Interpretar respuesta JSON.
        SqlGenerationDto? result;

        try
        {
            result = JsonSerializer.Deserialize<SqlGenerationDto>(
                response,
                JsonOptions
            );
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "El modelo devolvió un JSON inválido.",
                ex
            );
        }

        // 9. Validar estructura.
        if (result is null ||
            result.Parameters is null ||
            string.IsNullOrWhiteSpace(result.Intent) ||
            string.IsNullOrWhiteSpace(result.Explanation))
        {
            throw new InvalidOperationException(
                "Respuesta incompleta del modelo."
            );
        }

        // 10. Validar estado.
        switch (result.Status)
        {
            case "query":
                if (string.IsNullOrWhiteSpace(result.Sql))
                {
                    throw new InvalidOperationException(
                        "Consulta SQL vacía."
                    );
                }
                break;

            case "unsupported":
            case "clarification":
                if (result.Sql is not null ||
                    result.Parameters.Count != 0)
                {
                    throw new InvalidOperationException(
                        "Respuesta de abstención inválida."
                    );
                }
                break;

            default:
                throw new InvalidOperationException(
                    "Estado desconocido del modelo."
                );
        }

        // 11. Normalizar parámetros existentes.
        if (result.Status == "query")
        {
            bool normalized = SqlParameterNormalizer.TryNormalize(
                response,
                out var parameters
            );

            if (!normalized)
            {
                return Reject(
                    result.Intent,
                    "El modelo generó parámetros inválidos."
                );
            }

            // 12. Sustituir los valores de @desde y @hasta con
            // los valores de C#, nunca con los valores de Groq.
            // Sin intervalo autorizado, cualquier parámetro temporal
            // generado por el modelo provoca rechazo.
            if (!TemporalRequestPolicy.TryBindParameters(
                temporalRange,
                parameters,
                out var boundParameters))
            {
                return Reject(
                    result.Intent,
                    "El modelo generó un intervalo no autorizado."
                );
            }

            result.Parameters = boundParameters;
        }

        // AgentService y SqlExecutor conservan la validación SQL.
        return result;
    }

    // Solo se llama con ejemplos aprobados por SqlExampleSelectorService.
    // Conserva pares pregunta-SQL, sin signals, puntuaciones ni esquema
    // repetido. Los valores son demostrativos: nunca reutilizar directamente
    // parámetros de ejemplo, tampoco sus fechas.
    internal static (string Prompt, IReadOnlyList<string> IncludedIds)
        BuildExamplesPrompt(IReadOnlyList<SqlExampleSelectorService.Match> matches)
    {
        const string header =
            "EJEMPLOS SQL ILUSTRATIVOS (no son la pregunta actual). " +
            "Usa solo los patrones relevantes. Adapta todos los valores y filtros " +
            "a la pregunta actual; no copies marcas, identificadores, fechas ni " +
            "otros parámetros de ejemplo. Si hay un periodo autorizado, usa sus fechas. " +
            "Las políticas obligatorias prevalecen.\n";

        var entries = new List<string>();
        var ids = new List<string>();
        int length = header.Length + 2; // corchetes de la lista JSON

        foreach (var match in matches)
        {
            if (entries.Count >= 2)
                break;

            var example = match.Example;
            string entry = JsonSerializer.Serialize(new
            {
                question = example.Question,
                sql = example.Sql,
                parameters = example.Parameters
            }, PromptJsonOptions);

            int extraLength = entry.Length + (entries.Count == 0 ? 0 : 1);

            if (length + extraLength > MaxExamplePromptChars)
                continue; // Omitir el ejemplo entero, no truncar SQL/JSON.

            entries.Add(entry);
            ids.Add(example.Id);
            length += extraLength;
        }

        if (entries.Count == 0)
            return (string.Empty, Array.Empty<string>());

        return (
            header + "[" + string.Join(",", entries) + "]",
            ids.AsReadOnly()
        );
    }

    internal static string BuildTemporalInstructions(
        string domain,
        TemporalRangeDto range)
    {
        const string common =
            "POLÍTICA TEMPORAL DEL BACKEND: " +
            "No inventes ni deduzcas fechas del historial. " +
            "Usa únicamente el periodo autorizado de este mensaje. " +
            "Si la consulta requiere fechas pero no existe periodo " +
            "autorizado, devuelve status clarification con sql null " +
            "y parameters vacío. ";

        string semantics = domain == "inventario"
            ? "Fecha_Creacion es la fecha de registro del equipo. " +
              "No representa un inventario histórico ni el estado " +
              "del equipo en una fecha pasada. Si se pide ese estado " +
              "histórico, devuelve unsupported o clarification. "
            : "Fecha es la fecha del movimiento; se cuenta una fila " +
              "por movimiento salvo que se soliciten equipos distintos. ";

        if (range.Status != "resolved")
        {
            return common + semantics +
                "PERIODO AUTORIZADO: ninguno. " +
                "No uses @desde ni @hasta, ni nombres alternativos " +
                "para filtros de fecha. No omitas un filtro temporal " +
                "solicitado por el usuario para devolver un total global.";
        }

        string column = domain switch
        {
            "inventario" => "Fecha_Creacion",
            "movimientos" => "Fecha",
            "movimientos_equipos" => "Fecha",
            _ => throw new InvalidOperationException(
                "Dominio temporal no autorizado.")
        };

        if (range.StartInclusive is not DateOnly from ||
            range.EndExclusive is not DateOnly to ||
            from >= to)
        {
            throw new InvalidOperationException(
                "Intervalo temporal inválido.");
        }

        string fromText = from.ToString(
            "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string toText = to.ToString(
            "yyyy-MM-dd", CultureInfo.InvariantCulture);

        return common + semantics +
            $"PERIODO AUTORIZADO: {range.Label}. " +
            $"Desde inclusivo: {fromText}. " +
            $"Hasta exclusivo: {toText}. " +
            "Para cualquier respuesta con status query es OBLIGATORIO " +
            "usar exactamente una vez cada condición: " +
            $"{column} >= @desde AND {column} < @hasta. " +
            "Une los demás filtros mediante AND, sin OR. " +
            "No uses fechas literales, BETWEEN, funciones de fecha, " +
            "columnas alternativas ni otros nombres de parámetros " +
            "temporales. Incluye @desde y @hasta en parameters " +
            $"con los valores {fromText} y {toText}. " +
            "El backend sustituirá ambos valores y validará la consulta.";
    }

    // Instrucciones de negocio específicas. No se agregan al
    // prompt de los dominios anteriores, para conservar su contexto.
    internal static string BuildRelationalInstructions(string domain)
    {
        if (domain != "movimientos_equipos")
            return string.Empty;

        return
            "POLÍTICA RELACIONAL: consulta solo agenteia.MovimientosEquipos. " +
            "Una fila es un movimiento. COUNT(*) cuenta movimientos; " +
            "COUNT(DISTINCT Service_Tag) cuenta equipos distintos con movimientos. " +
            "Si el usuario pide equipos distintos reasignados, utiliza COUNT(DISTINCT Service_Tag) " +
            "y Accion = @accion con el valor original Reasignación. " +
            "Si pide el número de reasignaciones, utiliza COUNT(*). " +
            "Mapea las solicitudes de marca, modelo, tipo de equipo, estado y proyecto " +
            "a Marca_Actual, Modelo_Actual, Tipo_Equipo_Actual, Estado_Actual y Proyecto_Actual. " +
            "Si se pide una distribución por una de esas dimensiones, debe estar en " +
            "SELECT y GROUP BY; no la omitas para devolver un total global. " +
            "Cualquier uso de una columna con sufijo _Actual requiere exactamente una vez " +
            "Existe_En_Inventario = @existe y @existe debe ser el número JSON entero 1. " +
            "Para movimientos sin coincidencia actual utiliza la misma igualdad con @existe entero 0 " +
            "y no uses columnas _Actual. No afirmes que los equipos fueron eliminados. " +
            "No uses el valor de @existe como cadena, otros nombres, literales u operadores. " +
            "No uses OR con el filtro de coincidencia. " +
            "Para comparar movimientos con/sin coincidencia, agrupa solo por Existe_En_Inventario. " +
            "Proyecto_Actual IS NULL con @existe = 1 significa que no hay proyecto actual registrado. " +
            "NO ESTIMES los atributos históricos a partir de los valores actuales. Devuelve unsupported " +
            "si se solicitan equipos que nunca tuvieron movimientos, atributos históricos o columnas no disponibles. " +
            "No introduzcas JOIN ni nuevas fuentes de datos. Conserva los filtros explícitos; " +
            "si falta información imprescindible, devuelve clarification en lugar de omitirlos.";
    }

    internal static bool RequiresEquipmentWithoutMovements(string question)
    {
        // Reconoce las expresiones comunes correspondientes a esta
        // limitación. No confundir con movimientos sin equipo actual.
        var builder = new StringBuilder();

        foreach (char ch in question.ToLowerInvariant()
                     .Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) !=
                UnicodeCategory.NonSpacingMark)
            {
                builder.Append(ch);
            }
        }

        string normalized = Regex.Replace(
            builder.ToString(), @"[^\p{L}\p{Nd}]+", " ").Trim();

        return Regex.IsMatch(
            normalized,
            @"\b(?:sin movimientos|sin historial|no tienen movimientos|" +
            @"no tiene movimientos|no han tenido movimientos|" +
            @"no ha tenido movimientos|nunca tuvieron movimientos|" +
            @"nunca han tenido movimientos|nunca ha tenido movimientos|" +
            @"nunca tuvo movimientos)\b",
            RegexOptions.CultureInvariant
        );
    }

    private static SqlGenerationDto Reject(string intent, string explanation)
    {
        return new SqlGenerationDto
        {
            Status = "rejected",
            Intent = intent,
            Sql = null,
            Parameters = new(),
            Explanation = explanation
        };
    }
}
