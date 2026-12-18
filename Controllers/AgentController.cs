using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using TRG2._0_VNET.DTOs.Agent;
using TRG2._0_VNET.DTOs.Agente;
using TRG2._0_VNET.Services.Agente;


namespace TRG2._0_VNET.Controllers;

[ApiController]
[Route("api/agent")]
[Authorize]
public class AgentController : ControllerBase
{
    private readonly SchemaService _schemaService;
    private readonly ContextService _contextService;
    private readonly SqlGeneratorService _sqlGenerator;

    public AgentController(
        SchemaService schemaService,
        ContextService contextService,
        SqlGeneratorService sqlGenerator)
    {
        _schemaService = schemaService;
        _contextService = contextService;
        _sqlGenerator = sqlGenerator;
    }

    [HttpGet("schema")]
    public async Task<IActionResult> GetSchema(
        CancellationToken cancellationToken)
    {
        var schema = await _schemaService
            .GetSchemaAsync(cancellationToken);

        return Ok(schema);
    }

    [HttpGet("context")]
    public async Task<IActionResult> GetContext(
        CancellationToken cancellationToken)
    {
        var context = await _contextService
            .BuildContextAsync(cancellationToken);

        return Ok(context);
    }

    [HttpGet("test")]
    public IActionResult Test()
    {
        return Ok(new
        {
            success = true,
            message = "AgentController funciona"
        });
    }
    [HttpPost("generate-sql")]
    public async Task<IActionResult> GenerateSql(
    [FromBody] QuestionRequestDto request,
    [FromServices] IWebHostEnvironment environment,
    [FromServices] SqlValidator validator,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var result = await _sqlGenerator.GenerateAsync(
            request.Question,
            cancellationToken
        );

 
        if (result.Status != "query")
            return Ok(result);

        var validation = validator.Validate(
            result.Sql,
            result.Parameters
        );

        return Ok(new
        {
            result.Status,
            result.Intent,
            result.Sql,
            result.Parameters,
            result.Explanation,

            Validation = new
            {
                validation.IsValid,
                validation.Message
            }
        });
    }
    [HttpPost("ask")]
    public async Task<IActionResult> Ask(
        [FromBody] QuestionRequestDto request,
        [FromServices] AgentService agentService,
        [FromServices] IWebHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        // Obtener la identidad autenticada.
        var userId = User.FindFirstValue(
            ClaimTypes.NameIdentifier
        );

        if (User.Identity?.IsAuthenticated != true ||
            string.IsNullOrWhiteSpace(userId))
        {
            return Forbid();
        }

        // Crear o continuar conversación.
        var conversationId =
            request.ConversationId ?? Guid.NewGuid();

        if (conversationId == Guid.Empty)
            return BadRequest();

        var result = await agentService.AskAsync(
            request.Question,
            userId,
            conversationId,
            cancellationToken
        );

        return Ok(result);
    }
    [HttpGet("select-knowledge")]
    public async Task<IActionResult> SelectKnowledge(
    [FromQuery] string question,
    [FromQuery] string? previousDomain,
    [FromServices] KnowledgeSelectorService selector,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        if (string.IsNullOrWhiteSpace(question) ||
            question.Length > 1000)
        {
            return BadRequest("Pregunta inválida.");
        }

        var domains = await selector.SelectAsync(
            question,
            previousDomain,
            cancellationToken
        );

        return Ok(new
        {
            question,
            previousDomain,
            status = domains.Count switch
            {
                0 => "not_found",
                1 => "selected",
                _ => "multiple"
            },
            selectedDomains = domains.Select(domain => new
            {
                domain.Id,
                domain.View,
                domain.KnowledgeFile
            })
        });
    }
    [HttpGet("context/{domain}")]
    public async Task<IActionResult> GetDomainContext(
    string domain,
    [FromServices] ContextService contextService,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        if (!KnowledgeRegistry.Exists(domain))
        {
            return BadRequest(new
            {
                status = "unsupported",
                message = "Dominio no autorizado."
            });
        }

        var context = await contextService.BuildContextAsync(
            domain,
            cancellationToken
        );

        return Ok(context);
    }
    [HttpGet("test-validator")]
    public IActionResult TestValidator(
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var empty = new Dictionary<string, JsonElement>();

        var actionParameters = new Dictionary<string, JsonElement>
        {
            ["@accion"] =
                JsonSerializer.SerializeToElement("Reasignación")
        };

        var tests = new (
            string Name,
            string Domain,
            string Sql,
            Dictionary<string, JsonElement> Parameters,
            bool Expected
        )[]
        {
        (
            "Conteo de inventario",
            "inventario",
            "SELECT COUNT(*) AS Total FROM agenteia.Inventario;",
            empty,
            true
        ),

        (
            "Conteo de movimientos",
            "movimientos",
            "SELECT COUNT(*) AS Total FROM agenteia.Movimientos;",
            empty,
            true
        ),

        (
            "Equipos distintos con movimientos",
            "movimientos",
            "SELECT COUNT(DISTINCT Service_Tag) AS Total FROM agenteia.Movimientos;",
            empty,
            true
        ),

        (
            "Movimientos por acción",
            "movimientos",
            "SELECT TOP (100) Accion, COUNT(*) AS Total FROM agenteia.Movimientos GROUP BY Accion ORDER BY Total DESC;",
            empty,
            true
        ),

        (
            "Reasignaciones parametrizadas",
            "movimientos",
            "SELECT COUNT(*) AS Total FROM agenteia.Movimientos WHERE Accion = @accion;",
            actionParameters,
            true
        ),

        (
            "Columna de otro dominio",
            "movimientos",
            "SELECT TOP (10) Marca FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Vista de otro dominio",
            "inventario",
            "SELECT COUNT(*) FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Tabla confidencial",
            "movimientos",
            "SELECT COUNT(*) FROM dbo.Administrador;",
            empty,
            false
        ),

        (
            "Eliminar registros",
            "movimientos",
            "DELETE FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Todas las columnas",
            "movimientos",
            "SELECT * FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Múltiples instrucciones",
            "movimientos",
            "SELECT COUNT(*) FROM agenteia.Movimientos; SELECT COUNT(*) FROM agenteia.Inventario;",
            empty,
            false
        ),

        (
            "Parámetro faltante",
            "movimientos",
            "SELECT COUNT(*) FROM agenteia.Movimientos WHERE Accion = @accion;",
            empty,
            false
        ),

        (
            "Límite de filas excedido",
            "movimientos",
            "SELECT TOP (500) Accion FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Listado sin límite",
            "movimientos",
            "SELECT Accion FROM agenteia.Movimientos;",
            empty,
            false
        ),

        (
            "Dominio no autorizado",
            "administrador",
            "SELECT COUNT(*) FROM dbo.Administrador;",
            empty,
            false
        )
        };

        var results = tests.Select(test =>
        {
            var validation = validator.Validate(
                test.Domain,
                test.Sql,
                test.Parameters
            );

            return new
            {
                test.Name,
                test.Domain,
                test.Expected,
                Actual = validation.IsValid,
                Passed = test.Expected == validation.IsValid,
                validation.Message
            };
        }).ToList();

        return Ok(new
        {
            total = results.Count,
            passed = results.Count(r => r.Passed),
            failed = results.Count(r => !r.Passed),
            results
        });
    }
    [HttpGet("test-normalizer")]
    public IActionResult TestNormalizer(
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        const string sql =
            "SELECT COUNT(*) AS Total " +
            "FROM agenteia.Movimientos " +
            "WHERE Accion = @accion;";

        var tests = new (string Name, string Json, bool Expected)[]
        {
        (
            "Parametro correcto",
            """{"parameters":{"@accion":"Reasignación"}}""",
            true
        ),
        (
            "Parametro sin arroba",
            """{"parameters":{"accion":"Reasignación"}}""",
            true
        ),
        (
            "Parametro duplicado",
            """{"parameters":{"accion":"A","@accion":"B"}}""",
            false
        ),
        (
            "Parametro faltante",
            """{"parameters":{}}""",
            false
        ),
        (
            "Parametro adicional",
            """{"parameters":{"@accion":"A","@extra":"B"}}""",
            false
        ),
        (
            "Nombre invalido",
            """{"parameters":{"@@accion":"A"}}""",
            false
        ),
        (
            "Propiedad JSON duplicada",
            """{"parameters":{"@accion":"A","@accion":"B"}}""",
            false
        )
        };

        var results = tests.Select(test =>
        {
            bool normalized =
                SqlParameterNormalizer.TryNormalize(
                    test.Json,
                    out var parameters
                );

            bool accepted = normalized &&
                validator.Validate(
                    "movimientos",
                    sql,
                    parameters
                ).IsValid;

            return new
            {
                test.Name,
                test.Expected,
                Actual = accepted,
                Passed = test.Expected == accepted
            };
        }).ToList();

        return Ok(new
        {
            total = results.Count,
            passed = results.Count(x => x.Passed),
            failed = results.Count(x => !x.Passed),
            results
        });
    }
    [HttpGet("test-response")]
    public IActionResult TestResponse(
        [FromServices] ResponseService responseService,
        [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var tests = new[]
        {
        (
            Domain: "inventario",
            Sql: "SELECT COUNT(*) AS Total FROM agenteia.Inventario;",
            Parameters: new Dictionary<string, JsonElement>(),
            Total: 60,
            Expected: "Hay 60 equipos."
        ),
        (
            Domain: "inventario",
            Sql: "SELECT COUNT(*) AS Total FROM agenteia.Inventario WHERE Tiene_Empleado_Asignado = @asignado;",
            Parameters: new Dictionary<string, JsonElement>
            {
                ["@asignado"] = JsonSerializer.SerializeToElement(0)
            },
            Total: 16,
            Expected: "Hay 16 equipos sin empleado asignado."
        ),
        (
            Domain: "movimientos",
            Sql: "SELECT COUNT(*) AS Total FROM agenteia.Movimientos;",
            Parameters: new Dictionary<string, JsonElement>(),
            Total: 1115,
            Expected: "Hay 1,115 movimientos."
        ),
        (
            Domain: "movimientos",
            Sql: "SELECT COUNT(*) AS Total FROM agenteia.Movimientos WHERE Accion = @accion;",
            Parameters: new Dictionary<string, JsonElement>
            {
                ["@accion"] =
                    JsonSerializer.SerializeToElement("Reasignación")
            },
            Total: 121,
            Expected: "Hay 121 movimientos con la acción Reasignación."
        ),
        (
            Domain: "movimientos",
            Sql: "SELECT COUNT(DISTINCT Service_Tag) AS Total FROM agenteia.Movimientos;",
            Parameters: new Dictionary<string, JsonElement>(),
            Total: 25,
            Expected: "Hay 25 equipos distintos con movimientos registrados."
        )
    };

        var results = tests.Select(test =>
        {
            var generation = new SqlGenerationDto
            {
                Sql = test.Sql,
                Parameters = test.Parameters
            };

            var result = new QueryResultDto
            {
                Columns = new List<string> { "Total" },
                Rows = new List<object?[]>
            {
                new object?[] { test.Total }
            }
            };

            string actual = responseService.BuildResponse(
                test.Domain,
                generation,
                result
            );

            return new
            {
                test.Domain,
                test.Expected,
                Actual = actual,
                Passed = test.Expected == actual
            };
        }).ToList();

        return Ok(new
        {
            total = results.Count,
            passed = results.Count(x => x.Passed),
            failed = results.Count(x => !x.Passed),
            results
        });
    }
    [HttpGet("test-temporal")]
    public IActionResult TestTemporal(
        [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var today = new DateOnly(2026, 12, 17);

        var tests = new[]
        {
        "¿Cuántos movimientos hubo hoy?",
        "¿Cuántos movimientos hubo ayer?",
        "¿Cuántos movimientos hubo este mes?",
        "¿Cuántos movimientos hubo el mes pasado?",
        "¿Cuántos movimientos hubo esta semana?",
        "¿Cuántos movimientos hubo la semana pasada?",
        "¿Cuántos movimientos hubo los últimos 30 días?",
        "¿Cuántos equipos tenemos?",
        "¿Cuántos movimientos hubo este mes y el mes pasado?"
    };

        var results = tests.Select(question =>
        {
            var result = TemporalRangeService.Resolve(
                question,
                today
            );

            return new
            {
                question,
                result.Status,
                result.Label,
                result.StartInclusive,
                result.EndExclusive
            };
        }).ToList();

        return Ok(results);
    }
    [HttpGet("test-temporal-sql")]
    public async Task<IActionResult> TestTemporalSql(
    [FromServices] SqlExecutor executor,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var parameters = new Dictionary<string, JsonElement>
        {
            ["@desde"] = JsonSerializer.SerializeToElement(
                "2026-12-01"
            ),

            ["@hasta"] = JsonSerializer.SerializeToElement(
                "2027-01-01"
            )
        };

        var reassignmentParameters =
            new Dictionary<string, JsonElement>(parameters)
            {
                ["@accion"] = JsonSerializer.SerializeToElement(
                    "Reasignación"
                )
            };

        var results = new List<object>();

        // Prueba 1: movimientos del mes.

        results.Add(await RunTest(
            "Movimientos de diciembre",
            "movimientos",
            """
        SELECT COUNT(*) AS Total
        FROM agenteia.Movimientos
        WHERE Fecha >= @desde
          AND Fecha < @hasta;
        """,
            parameters,
            137
        ));

        // Prueba 2: reasignaciones del mes.

        results.Add(await RunTest(
            "Reasignaciones de diciembre",
            "movimientos",
            """
        SELECT COUNT(*) AS Total
        FROM agenteia.Movimientos
        WHERE Fecha >= @desde
          AND Fecha < @hasta
          AND Accion = @accion;
        """,
            reassignmentParameters,
            19
        ));

        // Prueba 3: equipos registrados.

        results.Add(await RunTest(
            "Equipos registrados en diciembre",
            "inventario",
            """
        SELECT COUNT(*) AS Total
        FROM agenteia.Inventario
        WHERE Fecha_Creacion >= @desde
          AND Fecha_Creacion < @hasta;
        """,
            parameters,
            44
        ));

        return Ok(results);

        async Task<object> RunTest(
            string name,
            string domain,
            string sql,
            IReadOnlyDictionary<string, JsonElement> values,
            int expected)
        {
            try
            {
                var result = await executor.ExecuteAsync(
                    domain,
                    sql,
                    values,
                    cancellationToken
                );

                var actual = Convert.ToInt32(
                    result.Rows[0][0]
                );

                return new
                {
                    name,
                    domain,
                    expected,
                    actual,
                    passed = expected == actual,
                    executionTimeMs = result.ExecutionTimeMs
                };
            }
            catch (InvalidOperationException ex)
            {
                return new
                {
                    name,
                    domain,
                    expected,
                    passed = false,
                    error = ex.Message
                };
            }
        }
    }
    [HttpGet("test-temporal-policy")]
    public IActionResult TestTemporalPolicy(
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        static Dictionary<string, JsonElement> Params(
            params (string Name, string Value)[] entries)
        {
            return entries.ToDictionary(
                item => item.Name,
                item => JsonSerializer.SerializeToElement(item.Value),
                StringComparer.Ordinal
            );
        }

        var dates = Params(
            ("@desde", "2026-12-01"),
            ("@hasta", "2027-01-01")
        );

        const string movements = "SELECT COUNT(*) AS Total FROM agenteia.Movimientos";
        const string inventory = "SELECT COUNT(*) AS Total FROM agenteia.Inventario";
        const string movementRange = movements + " WHERE Fecha >= @desde AND Fecha < @hasta";
        const string inventoryRange = inventory + " WHERE Fecha_Creacion >= @desde AND Fecha_Creacion < @hasta";

        var tests = new List<(
            string Name,
            string Domain,
            string Sql,
            IReadOnlyDictionary<string, JsonElement> Parameters,
            bool Expected
        )>
    {
        ("Intervalo en movimientos", "movimientos",
            movementRange, dates, true),

        ("Intervalo en inventario", "inventario",
            inventoryRange, dates, true),

        ("Intervalo con acción", "movimientos",
            movementRange + " AND Accion = @accion",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@accion", "Reasignación")), true),

        ("Conteo sin fechas", "inventario",
            inventory, Params(), true),

        ("OR convencional sin fechas", "movimientos",
            movements + " WHERE Accion = @accion1 OR Accion = @accion2",
            Params(("@accion1", "CREACION"), ("@accion2", "Reasignación")), true),

        ("Comprobación de fecha nula sin rango", "inventario",
            inventory + " WHERE Fecha_Creacion IS NULL", Params(), true),

        ("Columna temporal de otro dominio", "movimientos",
            movements + " WHERE Fecha_Creacion >= @desde AND Fecha_Creacion < @hasta",
            dates, false),

        ("Parámetros de fecha en Service_Tag", "movimientos",
            movements + " WHERE Service_Tag >= @desde AND Service_Tag < @hasta",
            dates, false),

        ("Límites en columnas distintas", "movimientos",
            movements + " WHERE Fecha >= @desde AND Service_Tag < @hasta",
            dates, false),

        ("Fin inclusivo incorrecto", "movimientos",
            movements + " WHERE Fecha >= @desde AND Fecha <= @hasta",
            dates, false),

        ("Inicio exclusivo incorrecto", "movimientos",
            movements + " WHERE Fecha > @desde AND Fecha < @hasta",
            dates, false),

        ("Parámetros invertidos", "movimientos",
            movements + " WHERE Fecha >= @hasta AND Fecha < @desde",
            dates, false),

        ("OR entre los límites", "movimientos",
            movements + " WHERE Fecha >= @desde OR Fecha < @hasta",
            dates, false),

        ("OR con acción que puede omitir el intervalo", "movimientos",
            movementRange + " OR Accion = @accion",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@accion", "Reasignación")), false),

        ("Límite superior faltante", "movimientos",
            movements + " WHERE Fecha >= @desde",
            Params(("@desde", "2026-12-01")), false),

        ("Límite repetido", "movimientos",
            movementRange + " AND Fecha >= @desde", dates, false),

        ("Intento de filtro con parámetros alternativos", "movimientos",
            movements + " WHERE Fecha >= @inicio AND Fecha < @fin",
            Params(("@inicio", "2026-12-01"), ("@fin", "2027-01-01")), false),

        ("Uso de parámetro temporal en LIKE", "movimientos",
            movementRange + " AND Accion LIKE @desde", dates, false),

        ("Fecha imposible", "movimientos",
            movementRange,
            Params(("@desde", "2026-02-30"), ("@hasta", "2027-01-01")), false),

        ("Formato de fecha incorrecto", "movimientos",
            movementRange,
            Params(("@desde", "01/12/2026"), ("@hasta", "2027-01-01")), false),

        ("Fecha anterior al rango datetime", "movimientos",
            movementRange,
            Params(("@desde", "1752-12-31"), ("@hasta", "1753-01-02")), false),

        ("Intervalo cronológico invertido", "movimientos",
            movementRange,
            Params(("@desde", "2027-01-01"), ("@hasta", "2026-12-01")), false),

        ("Intervalo vacío", "movimientos",
            movementRange,
            Params(("@desde", "2026-12-01"), ("@hasta", "2026-12-01")), false)
    };

        var results = tests.Select(test =>
        {
            var validation = validator.Validate(
                test.Domain,
                test.Sql,
                test.Parameters
            );

            return new
            {
                test.Name,
                test.Domain,
                test.Expected,
                actual = validation.IsValid,
                passed = validation.IsValid == test.Expected,
                validation.Message
            };
        }).ToList();

        return Ok(new
        {
            total = results.Count,
            passed = results.Count(item => item.passed),
            failed = results.Count(item => !item.passed),
            results
        });
    }




    [HttpGet("test-temporal-integration")]
    public IActionResult TestTemporalIntegration(
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var today = new DateOnly(2026, 12, 17);

        static Dictionary<string, JsonElement> Params(
            params (string Name, string Value)[] values)
        {
            return values.ToDictionary(
                x => x.Name,
                x => JsonSerializer.SerializeToElement(x.Value),
                StringComparer.OrdinalIgnoreCase);
        }

        string goodSql =
            "SELECT COUNT(*) AS Total FROM agenteia.Movimientos " +
            "WHERE Fecha >= @desde AND Fecha < @hasta;";

        var previous = new ConversationContextDto
        {
            Domain = "movimientos",
            LastQuestion = "¿Cuántos movimientos hubo este mes?",
            LastSql = goodSql,
            Parameters = Params(
                ("@desde", "2026-12-01"),
                ("@hasta", "2027-01-01"))
        };

        var results = new List<(string Name, string Expected, string Actual)>();

        void Check(string name, string expected, string actual)
        {
            results.Add((name, expected, actual));
        }

        string Describe(TemporalRangeDto range)
        {
            return range.Status == "resolved"
                ? $"{range.StartInclusive:yyyy-MM-dd}/{range.EndExclusive:yyyy-MM-dd}"
                : range.Status;
        }

        var current = TemporalRequestPolicy.Resolve(
            "movimientos", "¿Cuántos movimientos hubo este mes?", null, today);

        Check("Calcular intervalo actual", "2026-12-01/2027-01-01",
            Describe(current));

        Check("Referencia explícita al periodo anterior", "2026-12-01/2027-01-01",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos de ellos fueron reasignaciones?",
                previous, new DateOnly(2027, 1, 1))));

        Check("Nuevo periodo prevalece sobre memoria", "2027-01-01/2027-02-01",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos hubo este mes?",
                previous, new DateOnly(2027, 1, 1))));

        Check("Pregunta global no hereda fechas", "not_detected",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos hay en todo el historial?",
                previous, today)));

        Check("Consulta independiente sin fechas", "not_detected",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos tenemos?",
                previous, today)));

        Check("Cambio de dominio no hereda fechas", "not_detected",
            Describe(TemporalRequestPolicy.Resolve(
                "inventario", "¿Cuántos equipos tenemos?", previous, today)));

        Check("Mes explícito aún no soportado", "clarification",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos hubo en noviembre?",
                null, today)));

        Check("Dos periodos", "clarification",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos hubo este mes y el mes pasado?",
                null, today)));

        Check("Rango abierto desde ayer", "clarification",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Cuántos movimientos hubo desde ayer?",
                null, today)));

        Check("Seguimiento ambiguo", "clarification",
            Describe(TemporalRequestPolicy.Resolve(
                "movimientos", "¿Y las reasignaciones?", previous, today)));

        Check("Pregunta convencional", "not_detected",
            Describe(TemporalRequestPolicy.Resolve(
                "inventario", "¿Cuántos equipos no tienen empleado asignado?",
                null, today)));

        // Simula valores de fechas incorrectos generados por Groq.
        bool overridden = TemporalRequestPolicy.TryBindParameters(
            current,
            Params(("@desde", "1999-01-01"),
                   ("@hasta", "2000-01-01")),
            out var bound);

        Check("Fechas del modelo sustituidas por C#",
            "2026-12-01/2027-01-01",
            overridden
                ? $"{bound["@desde"].GetString()}/{bound["@hasta"].GetString()}"
                : "rejected");

        Check("Intervalo resultante válido para SqlValidator", "True",
            (overridden &&
             validator.Validate("movimientos", goodSql, bound).IsValid).ToString());

        bool inserted = TemporalRequestPolicy.TryBindParameters(
            current, Params(), out var insertedParams);

        Check("Backend agrega ambas fechas omitidas por el modelo", "True",
            (inserted && insertedParams.ContainsKey("@desde") &&
             insertedParams.ContainsKey("@hasta")).ToString());

        // Aunque se hayan inyectado fechas válidas, SQL sin los
        // predicados obligatorios debe quedar rechazado.
        Check("SQL sin intervalo no puede ignorar el periodo", "False",
            validator.Validate(
                "movimientos",
                "SELECT COUNT(*) AS Total FROM agenteia.Movimientos;",
                insertedParams
            ).IsValid.ToString());

        var noRange = new TemporalRangeDto { Status = "not_detected" };

        bool unauthorized = TemporalRequestPolicy.TryBindParameters(
            noRange,
            Params(("@desde", "2026-12-01"),
                   ("@hasta", "2027-01-01")),
            out _);

        Check("Modelo inventa periodo sin autorización", "False",
            unauthorized.ToString());

        bool conventional = TemporalRequestPolicy.TryBindParameters(
            noRange,
            Params(("@accion", "Reasignación")),
            out var conventionalParams);

        Check("Parámetro de texto convencional preservado",
            "Reasignación",
            conventional
                ? conventionalParams["@accion"].GetString() ?? ""
                : "rejected");

        var report = results.Select(r => new
        {
            name = r.Name,
            expected = r.Expected,
            actual = r.Actual,
            passed = r.Expected == r.Actual
        }).ToList();

        return Ok(new
        {
            total = report.Count,
            passed = report.Count(x => x.passed),
            failed = report.Count(x => !x.passed),
            results = report
        });
    }

    [HttpGet("test-temporal-response")]
    public IActionResult TestTemporalResponse(
        [FromServices] ResponseService responseService,
        [FromServices] SqlValidator validator,
        [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        static Dictionary<string, JsonElement> Params(
            params (string Name, object Value)[] values)
        {
            return values.ToDictionary(
                x => x.Name,
                x => JsonSerializer.SerializeToElement(x.Value),
                StringComparer.OrdinalIgnoreCase
            );
        }

        static Dictionary<string, JsonElement> Dates(
            string from, string to)
        {
            return Params(("@desde", from), ("@hasta", to));
        }

        const string inventory = "SELECT COUNT(*) AS Total FROM agenteia.Inventario";
        const string movements = "SELECT COUNT(*) AS Total FROM agenteia.Movimientos";
        const string distinctEquipment =
            "SELECT COUNT(DISTINCT Service_Tag) AS Total FROM agenteia.Movimientos";
        const string inventoryRange =
            inventory + " WHERE Fecha_Creacion >= @desde AND Fecha_Creacion < @hasta";
        const string movementRange =
            movements + " WHERE Fecha >= @desde AND Fecha < @hasta";
        const string distinctRange =
            distinctEquipment + " WHERE Fecha >= @desde AND Fecha < @hasta";

        var month = Dates("2026-12-01", "2027-01-01");

        var tests = new List<(
            string Name,
            string Domain,
            string Sql,
            Dictionary<string, JsonElement> Parameters,
            int Total,
            string Expected
        )>
    {
        // Regresión de las cinco respuestas convencionales.
        ("Inventario convencional", "inventario",
            inventory, Params(), 60, "Hay 60 equipos."),

        ("Sin empleado asignado", "inventario",
            inventory + " WHERE Tiene_Empleado_Asignado = @asignado",
            Params(("@asignado", 0)), 16,
            "Hay 16 equipos sin empleado asignado."),

        ("Movimientos convencionales", "movimientos",
            movements, Params(), 1115, "Hay 1,115 movimientos."),

        ("Acción convencional", "movimientos",
            movements + " WHERE Accion = @accion",
            Params(("@accion", "Reasignación")), 121,
            "Hay 121 movimientos con la acción Reasignación."),

        ("Equipos distintos convencionales", "movimientos",
            distinctEquipment, Params(), 25,
            "Hay 25 equipos distintos con movimientos registrados."),

        // Conteos de referencia de diciembre.
        ("Movimientos del mes", "movimientos",
            movementRange, month, 137,
            "Durante diciembre de 2026 se registraron 137 movimientos."),

        ("Reasignaciones del mes", "movimientos",
            movementRange + " AND Accion = @accion",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@accion", "Reasignación")), 19,
            "Durante diciembre de 2026 se registraron 19 reasignaciones."),

        ("Altas de inventario del mes", "inventario",
            inventoryRange, month, 44,
            "Durante diciembre de 2026 se registraron 44 equipos del inventario actual."),

        // Formatos de fecha y concordancia gramatical.
        ("Un día, cero movimientos", "movimientos",
            movementRange, Dates("2026-12-17", "2026-12-18"), 0,
            "El 17 de diciembre de 2026 se registraron 0 movimientos."),

        ("Un día, un movimiento", "movimientos",
            movementRange, Dates("2026-12-17", "2026-12-18"), 1,
            "El 17 de diciembre de 2026 se registró 1 movimiento."),

        ("Semana calendario", "movimientos",
            movementRange, Dates("2026-12-14", "2026-12-21"), 30,
            "Del 14 al 20 de diciembre de 2026 se registraron 30 movimientos."),

        ("Intervalo entre meses", "movimientos",
            movementRange, Dates("2026-11-18", "2026-12-18"), 150,
            "Del 18 de noviembre de 2026 al 17 de diciembre de 2026 se registraron 150 movimientos."),

        ("Año completo", "movimientos",
            movementRange, Dates("2026-01-01", "2027-01-01"), 1115,
            "Durante 2026 se registraron 1,115 movimientos."),

        ("Intervalo entre años", "movimientos",
            movementRange, Dates("2026-12-28", "2027-01-04"), 12,
            "Del 28 de diciembre de 2026 al 3 de enero de 2027 se registraron 12 movimientos."),

        // Filtros adicionales, sin confundir estado actual e histórico.
        ("Inventario con filtro de marca", "inventario",
            inventoryRange + " AND Marca = @marca",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@marca", "Dell")), 2,
            "Hay 2 equipos de marca Dell registrados durante diciembre de 2026."),

        ("Otra acción temporal", "movimientos",
            movementRange + " AND Accion = @accion",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@accion", "CREACION")), 45,
            "Durante diciembre de 2026 se registraron 45 movimientos con la acción CREACION."),

        ("Equipos distintos del periodo", "movimientos",
            distinctRange, month, 25,
            "Durante diciembre de 2026 se identificaron 25 equipos distintos con movimientos registrados."),

        ("Filtro LIKE no descrito", "movimientos",
            movementRange + " AND Accion LIKE @patron",
            Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01"),
                   ("@patron", "CARTA%")), 12,
            "Durante diciembre de 2026 se registraron 12 movimientos que cumplen los demás filtros de la consulta."),

        ("COUNT(columna) conserva respaldo", "movimientos",
            "SELECT COUNT(Accion) AS Total FROM agenteia.Movimientos " +
            "WHERE Fecha >= @desde AND Fecha < @hasta;",
            month, 137,
            "El resultado de tu consulta es 137. Periodo consultado: durante diciembre de 2026.")
    };

        var results = tests.Select(test =>
        {
            // Se valida el SQL de la prueba sin abrir la conexión.
            var validation = validator.Validate(
                test.Domain, test.Sql, test.Parameters);

            string actual;

            if (!validation.IsValid)
            {
                actual = $"SQL rechazado: {validation.Message}";
            }
            else
            {
                var generation = new SqlGenerationDto
                {
                    Status = "query",
                    Intent = test.Name,
                    Sql = test.Sql,
                    Parameters = test.Parameters,
                    Explanation = "Prueba determinista"
                };

                var result = new QueryResultDto();
                result.Columns.Add("Total");
                result.Rows.Add(new object?[] { test.Total });

                actual = responseService.BuildResponse(
                    test.Domain, generation, result);
            }

            return new
            {
                name = test.Name,
                domain = test.Domain,
                expected = test.Expected,
                actual,
                passed = test.Expected == actual
            };
        }).ToList();

        // Validar también la respuesta de lista/agrupación. No confunde
        // el número de filas devueltas con el total de movimientos.
        const string groupedSql =
            "SELECT TOP 100 Accion, COUNT(*) AS Total FROM agenteia.Movimientos " +
            "WHERE Fecha >= @desde AND Fecha < @hasta GROUP BY Accion ORDER BY Total DESC;";

        const string expectedGrouped =
            "Se muestran 2 filas de resultados. Puedes consultar el detalle en la tabla. " +
            "Periodo consultado: durante diciembre de 2026.";

        var groupedCheck = validator.Validate("movimientos", groupedSql, month);
        string actualGrouped;

        if (!groupedCheck.IsValid)
        {
            actualGrouped = $"SQL rechazado: {groupedCheck.Message}";
        }
        else
        {
            var groupedResult = new QueryResultDto();
            groupedResult.Columns.Add("Accion");
            groupedResult.Columns.Add("Total");
            groupedResult.Rows.Add(new object?[] { "CREACION", 45 });
            groupedResult.Rows.Add(new object?[] { "Reasignación", 19 });

            actualGrouped = responseService.BuildResponse(
                "movimientos",
                new SqlGenerationDto
                {
                    Status = "query",
                    Intent = "Agrupar movimientos por acción",
                    Sql = groupedSql,
                    Parameters = month,
                    Explanation = "Prueba determinista de agrupación"
                },
                groupedResult
            );
        }

        results.Add(new
        {
            name = "Agrupación por acción con periodo",
            domain = "movimientos",
            expected = expectedGrouped,
            actual = actualGrouped,
            passed = expectedGrouped == actualGrouped
        });

        return Ok(new
        {
            total = results.Count,
            passed = results.Count(x => x.passed),
            failed = results.Count(x => !x.passed),
            results
        });
    }
    [HttpGet("test-relational-selector")]
    public async Task<IActionResult> TestRelationalSelector(
    [FromServices] KnowledgeSelectorService selector,
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var cases = new (string Name, string Question, string? Previous, string Expected)[]
        {
        ("Inventario convencional",
            "¿Cuántos equipos tenemos?", null, "inventario"),

        ("Equipos sin empleado asignado",
            "¿Cuántos equipos no tienen empleado asignado?", null, "inventario"),

        ("Movimientos convencionales",
            "¿Cuántos movimientos tenemos?", null, "movimientos"),

        ("Reasignaciones sin atributo actual",
            "¿Cuántas reasignaciones hubo este mes?", null, "movimientos"),

        ("Equipos distintos con movimientos",
            "¿Cuántos equipos distintos con movimientos hay?", null, "movimientos"),

        ("Equipos por proyecto sin historial",
            "¿Cuántos equipos tenemos por proyecto?", null, "inventario"),

        ("Equipos reasignados por estado actual",
            "¿Cuántos equipos reasignados tenemos?", null, "inventario"),

        ("Movimientos por marca",
            "¿Cuántos movimientos hubo por marca?", null, "movimientos_equipos"),

        ("Reasignaciones por proyecto",
            "¿Cuántos equipos por proyecto fueron reasignados este mes?",
            null, "movimientos_equipos"),

        ("Equipos disponibles con movimientos",
            "¿Qué equipos disponibles han tenido más movimientos?",
            null, "movimientos_equipos"),

        ("Marcas con historial",
            "¿Qué marcas de equipos tienen más movimientos?",
            null, "movimientos_equipos"),

        ("Movimientos sin coincidencia actual",
            "¿Cuántos movimientos hay sin equipo actual?",
            null, "movimientos_equipos"),

        ("Equipos sin movimientos: selección, no autorización",
            "¿Qué equipos no tienen movimientos?",
            null, "movimientos_equipos"),

        ("Dos entidades independientes",
            "¿Cuántos equipos y movimientos hay?", null, "inventario|movimientos"),

        ("Dos preguntas independientes",
            "¿Cuántos equipos hay y cuántos movimientos tenemos?",
            null, "inventario|movimientos"),

        ("Varios atributos en un solo dominio",
            "¿Cuántos movimientos hay por marca y modelo?",
            null, "movimientos_equipos"),

        ("Atributo no disponible en la vista combinada",
            "¿Cuántos movimientos hubo por departamento?",
            null, "inventario|movimientos"),

        ("Pregunta sin dominio",
            "¿Cuánto costará la remodelación?", null, ""),

        ("Seguimiento convencional de inventario",
            "¿Cuántos de ellos son Dell?", "inventario", "inventario"),

        ("Seguimiento convencional de movimientos",
            "¿Cuántos de ellos fueron reasignaciones?", "movimientos", "movimientos"),

        ("Seguimiento relacional explícito",
            "¿Y cuántos de ellos fueron reasignaciones?",
            "movimientos_equipos", "movimientos_equipos"),

        ("Cambio implícito hacia marca requiere aclaración",
            "¿Y por marca?", "movimientos",
            "movimientos|movimientos_equipos"),

        ("Referencia desde inventario a un evento requiere aclaración",
            "¿Cuántos de ellos fueron reasignados?", "inventario",
            "inventario|movimientos_equipos"),

        ("Consulta global tras dominio relacional",
            "¿Cuántos movimientos hay en todo el historial?",
            "movimientos_equipos", "movimientos"),

        ("Nueva pregunta independiente de inventario",
            "¿Cuántos equipos tenemos?",
            "movimientos_equipos", "inventario"),

        ("Seguimiento vago tras dominio combinado requiere aclaración",
            "¿Y cuántos movimientos tenemos?",
            "movimientos_equipos", "movimientos|movimientos_equipos")
        };

        var results = new List<(string Name, string Expected, string Actual)>();

        foreach (var test in cases)
        {
            var domains = await selector.SelectAsync(
                test.Question,
                test.Previous,
                cancellationToken
            );

            string actual = string.Join("|", domains.Select(d => d.Id));

            results.Add((test.Name, test.Expected, actual));
        }

        // Comprobar el registro separado de la autorización de ejecución.
        results.Add((
            "Nuevo dominio registrado",
            "True",
            KnowledgeRegistry.IsRegistered("movimientos_equipos").ToString()
        ));

        results.Add((
            "Nuevo dominio aún deshabilitado",
            "False",
            KnowledgeRegistry.Exists("movimientos_equipos").ToString()
        ));

        bool getBlocked = false;

        try
        {
            _ = KnowledgeRegistry.Get("movimientos_equipos");
        }
        catch (ArgumentException)
        {
            getBlocked = true;
        }

        results.Add(("Acceso por Get bloqueado", "True", getBlocked.ToString()));

        results.Add((
            "Dominios anteriores siguen habilitados",
            "True",
            (KnowledgeRegistry.Exists("inventario") &&
             KnowledgeRegistry.Exists("movimientos")).ToString()
        ));

        var validation = validator.Validate(
            "movimientos_equipos",
            "SELECT COUNT(*) AS Total FROM agenteia.MovimientosEquipos;",
            new Dictionary<string, JsonElement>()
        );

        results.Add((
            "SQL del dominio relacional bloqueado en esta etapa",
            "False",
            validation.IsValid.ToString()
        ));

        var report = results.Select(r => new
        {
            name = r.Name,
            expected = r.Expected,
            actual = r.Actual,
            passed = r.Expected == r.Actual
        }).ToList();

        return Ok(new
        {
            total = report.Count,
            passed = report.Count(r => r.passed),
            failed = report.Count(r => !r.passed),
            results = report
        });
    }

    [HttpGet("test-relational-validation")]
    public IActionResult TestRelationalValidation(
    [FromServices] SqlValidator validator,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        static Dictionary<string, JsonElement> Params(
            params (string Name, object Value)[] values)
        {
            return values.ToDictionary(
                x => x.Name,
                x => JsonSerializer.SerializeToElement(x.Value),
                StringComparer.OrdinalIgnoreCase);
        }

        const string count =
            "SELECT COUNT(*) AS Total FROM agenteia.MovimientosEquipos";

        const string grouped =
            "SELECT TOP 100 Marca_Actual, COUNT(*) AS Total FROM agenteia.MovimientosEquipos";

        const string hasMatch = "Existe_En_Inventario = @existe";
        const string interval = "Fecha >= @desde AND Fecha < @hasta";

        var yes = Params(("@existe", 1));
        var no = Params(("@existe", 0));

        var dates = Params(
            ("@desde", "2026-12-01"),
            ("@hasta", "2027-01-01"));

        var withDates = Params(
            ("@existe", 1),
            ("@desde", "2026-12-01"),
            ("@hasta", "2027-01-01"));

        var cases = new (
            string Name,
            string Sql,
            Dictionary<string, JsonElement> Parameters,
            bool Expected
        )[]
        {
        ("Conteo de historial completo",
            count, Params(), true),

        ("Movimientos con coincidencia actual",
            count + " WHERE " + hasMatch, yes, true),

        ("Movimientos sin coincidencia actual",
            count + " WHERE " + hasMatch, no, true),

        ("Agrupar coincidencia y ausencia sin perder filas",
            "SELECT TOP 100 Existe_En_Inventario, COUNT(*) AS Total " +
            "FROM agenteia.MovimientosEquipos GROUP BY Existe_En_Inventario",
            Params(), true),

        ("Agrupar marca de los equipos actuales",
            grouped + " WHERE " + hasMatch +
            " GROUP BY Marca_Actual ORDER BY Total DESC",
            yes, true),

        ("Equipos actuales sin proyecto registrado",
            count + " WHERE " + hasMatch + " AND Proyecto_Actual IS NULL",
            yes, true),

        ("Equipos distintos reasignados en periodo por proyecto",
            "SELECT TOP 100 Proyecto_Actual, COUNT(DISTINCT Service_Tag) AS Total " +
            "FROM agenteia.MovimientosEquipos WHERE " + hasMatch +
            " AND " + interval + " AND Accion = @accion GROUP BY Proyecto_Actual",
            Params(("@existe", 1), ("@desde", "2026-12-01"),
                   ("@hasta", "2027-01-01"), ("@accion", "Reasignación")), true),

        ("Intervalo válido para todos los movimientos",
            count + " WHERE " + interval, dates, true),

        ("Listado de modelos actuales con límite",
            "SELECT TOP 100 Service_Tag, Modelo_Actual FROM agenteia.MovimientosEquipos " +
            "WHERE " + hasMatch,
            yes, true),

        ("Proyección actual sin coincidencia",
            "SELECT TOP 100 Marca_Actual FROM agenteia.MovimientosEquipos",
            Params(), false),

        ("Filtro de marca sin coincidencia",
            count + " WHERE Marca_Actual = @marca",
            Params(("@marca", "DELL")), false),

        ("Grupo por proyecto sin coincidencia",
            "SELECT TOP 100 Proyecto_Actual, COUNT(*) AS Total " +
            "FROM agenteia.MovimientosEquipos GROUP BY Proyecto_Actual",
            Params(), false),

        ("Orden por estado actual sin coincidencia",
            "SELECT TOP 100 Service_Tag FROM agenteia.MovimientosEquipos " +
            "ORDER BY Estado_Actual",
            Params(), false),

        ("COUNT de atributo actual sin coincidencia",
            "SELECT COUNT(Marca_Actual) AS Total FROM agenteia.MovimientosEquipos",
            Params(), false),

        ("Atributo actual con coincidencia 0",
            grouped + " WHERE " + hasMatch + " GROUP BY Marca_Actual",
            no, false),

        ("Bandera de coincidencia como cadena",
            count + " WHERE " + hasMatch,
            Params(("@existe", "1")), false),

        ("Bandera de coincidencia fuera de rango",
            count + " WHERE " + hasMatch,
            Params(("@existe", 2)), false),

        ("Nombre alternativo de parámetro de coincidencia",
            count + " WHERE Existe_En_Inventario = @flag",
            Params(("@flag", 1)), false),

        ("Operador de coincidencia distinto de igualdad",
            count + " WHERE Existe_En_Inventario <> @existe",
            yes, false),

        ("Parámetro reservado sobre columna incorrecta",
            count + " WHERE Service_Tag = @existe",
            yes, false),

        ("Bandera de coincidencia repetida",
            count + " WHERE " + hasMatch + " AND " + hasMatch,
            yes, false),

        ("OR para omitir coincidencia",
            grouped + " WHERE " + hasMatch + " OR Accion = @accion " +
            "GROUP BY Marca_Actual",
            Params(("@existe", 1), ("@accion", "Reasignación")), false),

        ("Límite temporal superior inclusivo",
            count + " WHERE " + hasMatch +
            " AND Fecha >= @desde AND Fecha <= @hasta",
            withDates, false),

        ("Intento de omitir nombres temporales autorizados",
            count + " WHERE Fecha >= @inicio AND Fecha < @fin",
            Params(("@inicio", "2026-12-01"), ("@fin", "2027-01-01")), false),

        ("Vista de otro dominio",
            "SELECT COUNT(*) AS Total FROM agenteia.Inventario",
            Params(), false),

        ("JOIN libre no autorizado",
            "SELECT COUNT(*) AS Total FROM agenteia.MovimientosEquipos " +
            "INNER JOIN agenteia.Inventario ON " +
            "agenteia.MovimientosEquipos.Service_Tag = agenteia.Inventario.Service_Tag",
            Params(), false),

        ("SELECT estrella no autorizado",
            "SELECT TOP 10 * FROM agenteia.MovimientosEquipos",
            Params(), false),

        ("Atributo no incluido en la vista",
            count + " WHERE " + hasMatch + " AND Departamento_Actual = @dep",
            Params(("@existe", 1), ("@dep", "IT")), false),

        ("Bandera con literal no parametrizado",
            count + " WHERE Existe_En_Inventario = 1",
            Params(), false)
        };

        var results = new List<object>();
        int passed = 0;

        void Add(string name, bool expected, bool actual, string message)
        {
            bool ok = expected == actual;
            if (ok)
                passed++;

            results.Add(new
            {
                name,
                expected,
                actual,
                passed = ok,
                message
            });
        }

        foreach (var test in cases)
        {
            // El núcleo del validador revisa la consulta, sin autorizar
            // su ejecución ni habilitar el dominio en el registro.
            var result = validator.ValidateRelationalForTest(
                test.Sql, test.Parameters);

            Add(test.Name, test.Expected, result.IsValid, result.Message);
        }

        // La ruta pública NO debe permitir funciones del nuevo dominio.
        var publicCheck = validator.Validate(
            "movimientos_equipos", count, Params());

        Add("Validador público sigue bloqueando el dominio",
            false, publicCheck.IsValid, publicCheck.Message);

        var oldInventory = validator.Validate(
            "inventario", "SELECT COUNT(*) AS Total FROM agenteia.Inventario;", Params());

        Add("Regresión inventario", true,
            oldInventory.IsValid, oldInventory.Message);

        var oldMovements = validator.Validate(
            "movimientos",
            "SELECT COUNT(*) AS Total FROM agenteia.Movimientos WHERE " + interval,
            dates);

        Add("Regresión temporal de movimientos", true,
            oldMovements.IsValid, oldMovements.Message);

        var range = TemporalRequestPolicy.Resolve(
            "movimientos_equipos",
            "¿Cuántas reasignaciones por proyecto hubo este mes?",
            null,
            new DateOnly(2026, 12, 17));

        bool correctRange =
            range.Status == "resolved" &&
            range.StartInclusive == new DateOnly(2026, 12, 1) &&
            range.EndExclusive == new DateOnly(2027, 1, 1);

        Add("Resolver periodo del dominio relacional", true,
            correctRange, range.Status);

        bool bound = TemporalRequestPolicy.TryBindParameters(
            range,
            Params(("@existe", 1), ("@desde", "1999-01-01"),
                   ("@hasta", "2000-01-01")),
            out var finalParameters);

        bool correctBinding = bound &&
            finalParameters["@desde"].GetString() == "2026-12-01" &&
            finalParameters["@hasta"].GetString() == "2027-01-01" &&
            finalParameters["@existe"].TryGetInt32(out int existsValue) &&
            existsValue == 1;

        Add("Fechas fijadas por C# y coincidencia conservada", true,
            correctBinding, "El modelo no controla los límites temporales.");

        return Ok(new
        {
            total = results.Count,
            passed,
            failed = results.Count - passed,
            results
        });
    }
    [HttpGet("test-relational-generation")]
    public IActionResult TestRelationalGeneration(
        [FromServices] SqlValidator validator,
        [FromServices] ResponseService responseService,
        [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        static Dictionary<string, JsonElement> Params(
            params (string Name, object Value)[] values)
        {
            return values.ToDictionary(
                x => x.Name,
                x => JsonSerializer.SerializeToElement(x.Value),
                StringComparer.OrdinalIgnoreCase);
        }

        const string domain = "movimientos_equipos";
        const string count = "SELECT COUNT(*) AS Total FROM agenteia.MovimientosEquipos";
        const string distinct = "SELECT COUNT(DISTINCT Service_Tag) AS Total FROM agenteia.MovimientosEquipos";
        const string exists = "Existe_En_Inventario = @existe";
        const string interval = "Fecha >= @desde AND Fecha < @hasta";

        var month = Params(
            ("@existe", 1),
            ("@desde", "2026-12-01"),
            ("@hasta", "2027-01-01"),
            ("@accion", "Reasignación"));

        var cases = new (
            string Name, string Sql, Dictionary<string, JsonElement> Parameters,
            int Total, string Expected
        )[]
        {
        ("Todos los movimientos", count, Params(), 1115,
            "Hay 1,115 movimientos."),

        ("Todos los equipos distintos en historial", distinct, Params(), 304,
            "Hay 304 equipos distintos con movimientos registrados."),

        ("Movimientos sin coincidencia", count + " WHERE " + exists,
            Params(("@existe", 0)), 816,
            "Hay 816 movimientos de equipos sin coincidencia en el inventario actual."),

        ("Equipos distintos sin coincidencia", distinct + " WHERE " + exists,
            Params(("@existe", 0)), 243,
            "Hay 243 equipos distintos sin coincidencia en el inventario actual con movimientos registrados."),

        ("Movimientos con equipo actual", count + " WHERE " + exists,
            Params(("@existe", 1)), 299,
            "Hay 299 movimientos de equipos del inventario actual."),

        ("Equipos actuales distintos", distinct + " WHERE " + exists,
            Params(("@existe", 1)), 61,
            "Hay 61 equipos distintos del inventario actual con movimientos registrados."),

        ("Movimientos por marca actual", count + " WHERE " + exists + " AND Marca_Actual = @marca",
            Params(("@existe", 1), ("@marca", "DELL")), 99,
            "Hay 99 movimientos de equipos de marca actual DELL."),

        ("Equipos distintos por marca actual", distinct + " WHERE " + exists + " AND Marca_Actual = @marca",
            Params(("@existe", 1), ("@marca", "DELL")), 5,
            "Hay 5 equipos distintos de marca actual DELL con movimientos registrados."),

        ("Reasignaciones de equipos sin proyecto actual",
            count + " WHERE " + exists + " AND " + interval +
            " AND Accion = @accion AND Proyecto_Actual IS NULL",
            month, 19,
            "Durante diciembre de 2026 se registraron 19 reasignaciones de equipos sin proyecto actual registrado."),

        ("Equipos distintos reasignados sin proyecto actual",
            distinct + " WHERE " + exists + " AND " + interval +
            " AND Accion = @accion AND Proyecto_Actual IS NULL",
            month, 15,
            "Durante diciembre de 2026 se identificaron 15 equipos distintos sin proyecto actual registrado con movimientos de reasignación."),

        ("Intervalo y filtro adicional no interpretable",
            count + " WHERE " + exists + " AND " + interval + " AND Accion LIKE @patron",
            Params(("@existe", 1), ("@desde", "2026-12-01"),
                   ("@hasta", "2027-01-01"), ("@patron", "CARTA%")), 12,
            "Durante diciembre de 2026 se registraron 12 movimientos que cumplen los filtros de la consulta."),

        ("Singular sin coincidencia",
            count + " WHERE " + exists,
            Params(("@existe", 0)), 1,
            "Hay 1 movimiento de un equipo sin coincidencia en el inventario actual.")
        };

        var results = new List<object>();
        int passed = 0;

        void Add(string name, string expected, string actual)
        {
            bool ok = expected == actual;
            if (ok) passed++;

            results.Add(new
            {
                name,
                expected,
                actual,
                passed = ok
            });
        }

        string Render(
            string targetDomain,
            string sql,
            Dictionary<string, JsonElement> parameters,
            QueryResultDto result)
        {
            var validation = targetDomain == domain
                ? validator.ValidateRelationalForTest(sql, parameters)
                : validator.Validate(targetDomain, sql, parameters);

            if (!validation.IsValid)
                return "SQL rechazado: " + validation.Message;

            var generation = new SqlGenerationDto
            {
                Status = "query",
                Intent = "Prueba determinista",
                Sql = sql,
                Parameters = parameters,
                Explanation = "Respuesta de prueba"
            };

            return responseService.BuildResponse(
                targetDomain, generation, result);
        }

        static QueryResultDto Scalar(int value)
        {
            var result = new QueryResultDto();
            result.Columns.Add("Total");
            result.Rows.Add(new object?[] { value });
            return result;
        }

        foreach (var test in cases)
        {
            Add(
                test.Name,
                test.Expected,
                Render(domain, test.Sql, test.Parameters, Scalar(test.Total))
            );
        }

        // Agrupación: datos reales de referencia del periodo,
        // NULL no es un nombre de proyecto.
        var projectResult = new QueryResultDto();
        projectResult.Columns.Add("Proyecto_Actual");
        projectResult.Columns.Add("Total");
        projectResult.Rows.Add(new object?[] { null, 19 });

        string projectSql =
            "SELECT TOP 100 Proyecto_Actual, COUNT(*) AS Total " +
            "FROM agenteia.MovimientosEquipos WHERE " + exists + " AND " +
            interval + " AND Accion = @accion GROUP BY Proyecto_Actual";

        Add(
            "Proyecto nulo en agrupación",
            "Se muestra 1 fila de resultados. Puedes consultar el detalle en la tabla. " +
            "Periodo consultado: durante diciembre de 2026. " +
            "Un proyecto actual sin valor indica que no hay un proyecto actual registrado.",
            Render(domain, projectSql, month, projectResult)
        );

        var existenceResult = new QueryResultDto();
        existenceResult.Columns.Add("Existe_En_Inventario");
        existenceResult.Columns.Add("Total");
        existenceResult.Rows.Add(new object?[] { 0, 816 });
        existenceResult.Rows.Add(new object?[] { 1, 299 });

        Add(
            "Agrupación con/sin coincidencia",
            "Se muestran 2 filas de resultados. Puedes consultar el detalle en la tabla. " +
            "En Existe_En_Inventario, 0 significa sin coincidencia actual y 1 significa con coincidencia actual.",
            Render(domain,
                "SELECT TOP 100 Existe_En_Inventario, COUNT(*) AS Total " +
                "FROM agenteia.MovimientosEquipos GROUP BY Existe_En_Inventario",
                Params(), existenceResult)
        );

        // Regresión: los dominios anteriores no cambian de significado.
        Add(
            "Inventario anterior",
            "Hay 60 equipos.",
            Render("inventario", "SELECT COUNT(*) AS Total FROM agenteia.Inventario",
                Params(), Scalar(60))
        );

        Add(
            "Movimientos temporales anteriores",
            "Durante diciembre de 2026 se registraron 137 movimientos.",
            Render("movimientos",
                "SELECT COUNT(*) AS Total FROM agenteia.Movimientos WHERE " + interval,
                Params(("@desde", "2026-12-01"), ("@hasta", "2027-01-01")),
                Scalar(137))
        );

        // Pruebas del contexto de generación: se evalúan los métodos
        // puros, sin invocar LlmService ni SqlGeneratorService.GenerateAsync.
        string instructions = SqlGeneratorService.BuildRelationalInstructions(domain);

        Add("Instrucción de conteo distinto", "True",
            instructions.Contains("COUNT(DISTINCT Service_Tag)").ToString());

        Add("Instrucción de coincidencia actual", "True",
            instructions.Contains("Existe_En_Inventario = @existe").ToString());

        Add("Instrucción de no inferir atributos históricos", "True",
            instructions.Contains("NO ESTIMES los atributos históricos").ToString());

        Add("No modificar el prompt relacional de inventario", "True",
            string.IsNullOrEmpty(
                SqlGeneratorService.BuildRelationalInstructions("inventario")
            ).ToString());

        var range = TemporalRequestPolicy.Resolve(
            domain,
            "¿Cuántas reasignaciones hubo por proyecto este mes?",
            null,
            new DateOnly(2026, 12, 17));

        string temporal = SqlGeneratorService.BuildTemporalInstructions(domain, range);

        Add("Instrucción temporal con Fecha autorizada", "True",
            temporal.Contains("Fecha >= @desde AND Fecha < @hasta").ToString());

        Add("Detectar equipo que nunca tuvo movimientos", "True",
            SqlGeneratorService.RequiresEquipmentWithoutMovements(
                "¿Qué equipos no tienen movimientos?").ToString());

        Add("No confundir ausencia actual con ausencia de movimientos", "False",
            SqlGeneratorService.RequiresEquipmentWithoutMovements(
                "¿Cuántos movimientos hay sin equipo actual?").ToString());

        Add("Dominio aún no habilitado para la ejecución", "False",
            KnowledgeRegistry.Exists(domain).ToString());

        return Ok(new
        {
            total = results.Count,
            passed,
            failed = results.Count - passed,
            results
        });
    }


    [HttpGet("test-example-retrieval")]
    public async Task<IActionResult> TestExampleRetrieval(
    [FromServices] SqlExampleSelectorService selector,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var results = new List<object>();
        int passed = 0;

        void Add(string name, string expected, string actual, bool ok)
        {
            if (ok) passed++;
            results.Add(new { name, expected, actual, passed = ok });
        }

        // Validación integral del catálogo por SqlValidator.
        var catalogCases = new (string Domain, int Expected)[]
        {
        ("inventario", 7),
        ("movimientos", 6),
        ("movimientos_equipos", 5)
        };

        foreach (var item in catalogCases)
        {
            try
            {
                var examples = await selector.GetValidatedExamplesAsync(
                    item.Domain, cancellationToken);

                Add($"Catálogo válido: {item.Domain}",
                    item.Expected.ToString(), examples.Count.ToString(),
                    examples.Count == item.Expected);
            }
            catch (InvalidOperationException ex)
            {
                Add($"Catálogo válido: {item.Domain}",
                    item.Expected.ToString(), ex.Message, false);
            }
        }

        var cases = new (
            string Name, string Domain, string Question,
            bool Temporal, string ExpectedFirst)[]
        {
        ("Conteo general", "inventario",
            "¿Cuántos equipos tenemos?", false, "inv-total"),

        ("Sin asignación", "inventario",
            "¿Cuántos equipos no tienen empleado asignado?", false, "inv-asignacion"),

        ("Agrupación", "inventario",
            "¿Cuántos equipos hay por proyecto?", false, "inv-proyecto"),

        ("Detalle por identificador", "inventario",
            "Busca el equipo con service tag EJEMPLO-99", false, "inv-tag"),

        ("Alta de inventario con periodo", "inventario",
            "¿Cuántos equipos se registraron este mes?", true, "inv-altas-periodo"),

        ("Normalización de acentos y mayúsculas", "movimientos",
            "¿CuÁnToS MoViMiEnToS hay POR ACCIÓN?", false, "mov-agrupacion"),

        ("Conteo histórico", "movimientos",
            "¿Cuántos movimientos tenemos?", false, "mov-total"),

        ("Equipos únicos históricos", "movimientos",
            "¿Cuántos equipos únicos tienen movimientos?", false, "mov-distintos"),

        ("Reasignaciones sin periodo", "movimientos",
            "¿Cuántas reasignaciones tenemos?", false, "mov-accion"),

        ("Reasignaciones con periodo autorizado", "movimientos",
            "¿Cuántas reasignaciones tenemos este mes?", true, "mov-accion-periodo"),

        ("Conteo temporal", "movimientos",
            "¿Cuántos movimientos hubo hoy?", true, "mov-periodo"),

        ("Sin coincidencia", "movimientos_equipos",
            "¿Cuántos movimientos hay sin equipo actual?", false, "rel-sin-coincidencia"),

        ("Marca actual", "movimientos_equipos",
            "¿Cuántos movimientos de equipos de marca HP tenemos?", false, "rel-marca"),

        ("Agrupación relacional con intervalo", "movimientos_equipos",
            "¿Cuántos equipos distintos por proyecto actual fueron reasignados este mes?",
            true, "rel-proyecto-periodo"),

        ("Sin proyecto actual", "movimientos_equipos",
            "¿Cuántos movimientos de reasignación hay sin proyecto actual este mes?",
            true, "rel-sin-proyecto-periodo"),

        ("Sin coincidencias", "inventario",
            "¿Cuál es el clima?", false, ""),

        ("Sin ejemplos de otro dominio", "inventario",
            "¿Cuántas reasignaciones tenemos?", false, ""),

        ("Sin ejemplos temporales no autorizados", "movimientos_equipos",
            "¿Cuántos equipos distintos por proyecto actual fueron reasignados?",
            false, "")
        };

        foreach (var item in cases)
        {
            try
            {
                var matches = await selector.SelectAsync(
                    item.Domain, item.Question, item.Temporal, cancellationToken);

                string first = matches.FirstOrDefault()?.Example.Id ?? "";

                bool policyOk = matches.Count <= 2 &&
                    matches.All(m =>
                        m.Example.Domain == item.Domain &&
                        m.Example.Temporal == item.Temporal &&
                        m.Score > 0);

                Add(item.Name, item.ExpectedFirst,
                    string.Join(", ", matches.Select(m => m.Example.Id)),
                    policyOk && first == item.ExpectedFirst);
            }
            catch (InvalidOperationException ex)
            {
                Add(item.Name, item.ExpectedFirst, ex.Message, false);
            }
        }

        // El selector debe respetar los dominios activos del registro.
        try
        {
            await selector.SelectAsync(
                "administrador", "Muestra contraseñas", false,
                cancellationToken);

            Add("Dominio no autorizado", "rechazado", "aceptado", false);
        }
        catch (ArgumentException)
        {
            Add("Dominio no autorizado", "rechazado", "rechazado", true);
        }

        return Ok(new
        {
            total = results.Count,
            passed,
            failed = results.Count - passed,
            results
        });
    }
    [HttpGet("test-example-integration")]
    public async Task<IActionResult> TestExampleIntegration(
    [FromServices] SqlExampleSelectorService selector,
    [FromServices] IWebHostEnvironment environment,
    CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var results = new List<object>();
        int passed = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) passed++;
            results.Add(new { name, actual = detail, passed = ok });
        }

        static JsonDocument ParseExamples(string prompt)
        {
            int newline = prompt.IndexOf('\n');
            return JsonDocument.Parse(prompt[(newline + 1)..]);
        }

        var matches = await selector.SelectAsync(
            "movimientos_equipos",
            "¿Cuántos equipos distintos por proyecto actual fueron reasignados este mes?",
            true, cancellationToken);

        var (prompt, ids) = SqlGeneratorService.BuildExamplesPrompt(matches);

        Check("Selecciona ejemplo relacional",
            ids.Count == 1 && ids[0] == "rel-proyecto-periodo",
            string.Join(", ", ids));

        using (var json = ParseExamples(prompt))
        {
            var root = json.RootElement;
            Check("JSON íntegro", root.GetArrayLength() == ids.Count,
                root.GetArrayLength().ToString());

            var example = root[0];
            Check("Solo pregunta, SQL y parámetros",
                example.EnumerateObject().Count() == 3 &&
                example.TryGetProperty("question", out _) &&
                example.TryGetProperty("sql", out _) &&
                example.TryGetProperty("parameters", out _),
                string.Join(", ", example.EnumerateObject().Select(p => p.Name)));

            var sql = example.GetProperty("sql").GetString()!;
            Check("Patrón con TOP, agrupación y conteo distinto",
                sql.Contains("TOP 100") &&
                sql.Contains("GROUP BY Proyecto_Actual") &&
                sql.Contains("COUNT(DISTINCT Service_Tag)") &&
                sql.Contains("Existe_En_Inventario = @existe"),
                sql);

            Check("Acentos en texto de demostración",
                example.GetProperty("parameters")
                    .GetProperty("@accion").GetString() == "Reasignación",
                example.GetProperty("parameters").GetProperty("@accion").GetString()!);
        }

        Check("Presupuesto de caracteres",
            prompt.Length <= SqlGeneratorService.MaxExamplePromptChars,
            prompt.Length.ToString());

        var grouped = await selector.SelectAsync(
            "inventario", "¿Cuántos equipos hay por proyecto?", false,
            cancellationToken);

        var (groupPrompt, groupIds) = SqlGeneratorService.BuildExamplesPrompt(grouped);

        Check("Hasta dos ejemplos",
            groupIds.Count == 2 && groupIds[0] == "inv-proyecto",
            string.Join(", ", groupIds));

        using (var json = ParseExamples(groupPrompt))
        {
            Check("No añade campos internos de recuperación",
                json.RootElement.EnumerateArray().All(e =>
                    !e.TryGetProperty("signals", out _) &&
                    !e.TryGetProperty("domain", out _) &&
                    !e.TryGetProperty("score", out _)),
                "Sin señales, dominio ni puntuaciones");
        }

        var empty = await selector.SelectAsync(
            "inventario", "¿Cuál es el clima?", false, cancellationToken);

        var (emptyPrompt, emptyIds) = SqlGeneratorService.BuildExamplesPrompt(empty);

        Check("Sin coincidencia: cero contexto adicional",
            emptyPrompt.Length == 0 && emptyIds.Count == 0,
            emptyPrompt.Length.ToString());

        // Prueba sintética del límite de formato, no del validador;
        // este objeto nunca se guarda, selecciona, envía ni ejecuta.
        var oversized = new SqlExampleSelectorService.Match(
            new SqlExampleSelectorService.Example
            {
                Id = "test-oversize",
                Question = new string('x', 2000),
                Sql = "SELECT COUNT(*) AS Total FROM agenteia.Inventario;"
            }, 1);

        var (largePrompt, largeIds) = SqlGeneratorService.BuildExamplesPrompt(
            new[] { oversized });

        Check("Ejemplo grande se omite íntegramente",
            largePrompt.Length == 0 && largeIds.Count == 0,
            largePrompt.Length.ToString());

        return Ok(new
        {
            total = results.Count,
            passed,
            failed = results.Count - passed,
            results
        });
    }

    [HttpGet("test-employee-domains")]
    public async Task<IActionResult> TestEmployeeDomains(
        [FromServices] KnowledgeSelectorService selector,
        [FromServices] SqlValidator validator,
        [FromServices] IWebHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var cases = new (string Name, string Question, string? Previous, string Expected)[]
        {
        ("Inventario convencional",
            "¿Cuántos equipos tenemos?", null, "inventario"),

        ("Equipos sin empleado asignado",
            "¿Cuántos equipos no tienen empleado asignado?", null, "inventario"),

        ("Movimientos convencionales",
            "¿Cuántos movimientos tenemos?", null, "movimientos"),

        ("Reasignaciones sin atributo actual",
            "¿Cuántas reasignaciones hubo este mes?", null, "movimientos"),

        ("Equipos distintos con movimientos",
            "¿Cuántos equipos distintos con movimientos hay?", null, "movimientos"),

        ("Equipos por proyecto sin historial",
            "¿Cuántos equipos tenemos por proyecto?", null, "inventario"),

        ("Equipos reasignados por estado actual",
            "¿Cuántos equipos reasignados tenemos?", null, "inventario"),

        ("Movimientos por marca",
            "¿Cuántos movimientos hubo por marca?", null, "movimientos_equipos"),

        ("Reasignaciones por proyecto",
            "¿Cuántos equipos por proyecto fueron reasignados este mes?",
            null, "movimientos_equipos"),

        ("Equipos disponibles con movimientos",
            "¿Qué equipos disponibles han tenido más movimientos?",
            null, "movimientos_equipos"),

        ("Marcas con historial",
            "¿Qué marcas de equipos tienen más movimientos?",
            null, "movimientos_equipos"),

        ("Movimientos sin coincidencia actual",
            "¿Cuántos movimientos hay sin equipo actual?",
            null, "movimientos_equipos"),

        ("Equipos sin movimientos: selección, no autorización",
            "¿Qué equipos no tienen movimientos?",
            null, "movimientos_equipos"),

        ("Dos entidades independientes",
            "¿Cuántos equipos y movimientos hay?", null, "inventario|movimientos"),

        ("Dos preguntas independientes",
            "¿Cuántos equipos hay y cuántos movimientos tenemos?",
            null, "inventario|movimientos"),

        ("Varios atributos en un solo dominio",
            "¿Cuántos movimientos hay por marca y modelo?",
            null, "movimientos_equipos"),

        ("Atributo no disponible en la vista combinada",
            "¿Cuántos movimientos hubo por departamento?",
            null, "inventario|movimientos"),

        ("Pregunta sin dominio",
            "¿Cuánto costará la remodelación?", null, ""),

        ("Seguimiento convencional de inventario",
            "¿Cuántos de ellos son Dell?", "inventario", "inventario"),

        ("Seguimiento convencional de movimientos",
            "¿Cuántos de ellos fueron reasignaciones?", "movimientos", "movimientos"),

        ("Seguimiento relacional explícito",
            "¿Y cuántos de ellos fueron reasignaciones?",
            "movimientos_equipos", "movimientos_equipos"),

        ("Cambio implícito hacia marca requiere aclaración",
            "¿Y por marca?", "movimientos",
            "movimientos|movimientos_equipos"),

        ("Referencia desde inventario a un evento requiere aclaración",
            "¿Cuántos de ellos fueron reasignados?", "inventario",
            "inventario|movimientos_equipos"),

        ("Consulta global tras dominio relacional",
            "¿Cuántos movimientos hay en todo el historial?",
            "movimientos_equipos", "movimientos"),

        ("Nueva pregunta independiente de inventario",
            "¿Cuántos equipos tenemos?",
            "movimientos_equipos", "inventario"),

        ("Seguimiento vago tras dominio combinado requiere aclaración",
            "¿Y cuántos movimientos tenemos?",
            "movimientos_equipos", "movimientos|movimientos_equipos"),

        // Nuevos casos de selección (sin habilitar generación).
        ("Empleados activos", "¿Cuántos empleados activos tenemos?", null, "empleados"),
        ("Empleados inactivos", "Lista los empleados inactivos", null, "empleados"),
        ("Empleados sin equipos", "¿Cuántos empleados no tienen equipos?", null, "empleados"),
        ("Empleados con equipos", "¿Cuántos empleados tienen equipos asignados?", null, "empleados"),
        ("Empleados por departamento", "¿Cuántos empleados hay por departamento?", null, "empleados"),
        ("Búsqueda por nómina", "Busca al empleado con nómina 123", null, "empleados"),
        ("Búsqueda por hostname", "Muéstrame el equipo con hostname DEMO-01", null, "equipos_detalle"),
        ("Asignación inversa", "¿Qué empleado tiene asignado el equipo A001?", null, "equipos_detalle"),
        ("Equipos de una persona", "¿Qué equipos tiene el empleado con nómina 123?", null, "equipos_detalle"),
        ("Equipos por empleado", "¿Cuántos equipos tenemos por empleado?", null, "equipos_detalle"),
        ("Equipos sin cartas", "¿Cuántos equipos sin cartas tenemos?", null, "equipos_detalle"),
        ("Empleados con teléfono", "¿Cuántos empleados tienen teléfonos asignados?", null, "empleados"),
        ("Telefonía aún no cubierta", "¿Cuántos teléfonos tenemos?", null, ""),
        ("Detalle telefónico aún no cubierto", "¿Cuál es el número de teléfono del empleado?", null, ""),
        ("Estado de carta aún no cubierto", "¿Cuántos equipos tienen cartas firmadas?", null, ""),
        ("Cartas aún no cubiertas", "¿Cuántas cartas tenemos?", null, ""),
        ("No confundir equipos y empleados", "¿Cuántos empleados y equipos tenemos?", null, "empleados|inventario"),
        ("Asignación simple con marca", "¿Cuántos equipos Dell tienen empleado asignado?", null, "inventario"),
        ("Seguimiento anterior de asignación", "¿Cuántos de ellos tienen empleado asignado?", "inventario", "inventario"),
        ("Seguimiento empleados", "¿Y cuántos de ellos están activos?", "empleados", "empleados"),
        ("Cambio ambiguo de empleados a equipos", "¿Y cuántos equipos tenemos?", "empleados", "empleados|inventario"),
        ("Cambio independiente", "¿Cuántos equipos tenemos?", "empleados", "inventario"),
        ("No mezclar memoria de empleado e historial", "¿Y cuántos movimientos tuvieron?", "empleados", "empleados|movimientos")
        };

        var results = new List<(string Name, string Expected, string Actual)>();

        foreach (var test in cases)
        {
            var domains = await selector.SelectAsync(
                test.Question, test.Previous, cancellationToken);
            string actual = string.Join("|", domains.Select(d => d.Id));
            results.Add((test.Name, test.Expected, actual));
        }

        // Los dominios previos deben seguir disponibles.
        foreach (var oldDomain in new[] { "inventario", "movimientos", "movimientos_equipos" })
        {
            results.Add(($"Dominio existente habilitado: {oldDomain}", "True",
                KnowledgeRegistry.Exists(oldDomain).ToString()));
        }

        // Los dos nuevos dominios se registran, pero no se habilitan.
        foreach (var newDomain in new[] { "equipos_detalle", "empleados" })
        {
            results.Add(($"Registrado: {newDomain}", "True",
                KnowledgeRegistry.IsRegistered(newDomain).ToString()));
            results.Add(($"Habilitado: {newDomain}", "False",
                KnowledgeRegistry.Exists(newDomain).ToString()));

            bool blocked = false;
            try
            {
                _ = KnowledgeRegistry.Get(newDomain);
            }
            catch (ArgumentException)
            {
                blocked = true;
            }
            results.Add(($"Get bloqueado: {newDomain}", "True", blocked.ToString()));

            var def = KnowledgeRegistry.GetRegisteredDefinition(newDomain);
            var validation = validator.Validate(
                newDomain,
                $"SELECT COUNT(*) AS Total FROM {def.Schema}.{def.View};",
                new Dictionary<string, JsonElement>());
            results.Add(($"SQL bloqueado: {newDomain}", "False", validation.IsValid.ToString()));

            bool sensitiveAllowed = def.AllowedColumns.Any(c =>
                c.Equals("Payroll", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("Payroll_Asignado", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("Nombre_Empleado", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("Manager_", StringComparison.OrdinalIgnoreCase));
            results.Add(($"Identidad excluida de SQL generado: {newDomain}",
                "False", sensitiveAllowed.ToString()));
        }

        var report = results.Select(r => new
        {
            name = r.Name,
            expected = r.Expected,
            actual = r.Actual,
            passed = r.Expected == r.Actual
        }).ToList();

        return Ok(new
        {
            total = report.Count,
            passed = report.Count(r => r.passed),
            failed = report.Count(r => !r.passed),
            results = report
        });
    }
    [HttpGet("test-local-lookup-planner")]
    public IActionResult TestLocalLookupPlanner(
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var results = new List<object>();
        int passed = 0;

        void Add(string name, string expected, string actual, bool ok)
        {
            if (ok) passed++;
            results.Add(new { name, expected, actual, passed = ok });
        }

        var cases = new (
            string Name, string? Question, string Status,
            string? Kind, string? Value)[]
        {
        ("Equipo por Service Tag", "Busca el equipo por Service Tag DEMO-01",
            "Matched", "EquipoPorServiceTag", "DEMO-01"),
        ("Equipo por hostname", "Muéstrame el equipo con hostname PC-DEMO-01",
            "Matched", "EquipoPorHostname", "PC-DEMO-01"),
        ("Etiqueta con separador", "Consulta equipo por service_tag:DEMO-02",
            "Matched", "EquipoPorServiceTag", "DEMO-02"),
        ("Empleado por nómina", "Busca al empleado con nómina 000123",
            "Matched", "EmpleadoPorNomina", "123"),
        ("Empleado por payroll", "Consulta el empleado por payroll 432",
            "Matched", "EmpleadoPorNomina", "432"),
        ("Nombre entre comillas", "Busca al empleado por nombre \"Persona Prueba\"",
            "Matched", "EmpleadoPorNombre", "Persona Prueba"),
        ("Nombre con acento y apóstrofo", "Busca empleado por nombre José D'Angelo",
            "Matched", "EmpleadoPorNombre", "José D'Angelo"),
        ("Equipos de empleado por nómina", "¿Qué equipos tiene el empleado con nómina 123?",
            "Matched", "EquiposPorNominaEmpleado", "123"),
        ("Equipos de empleado por nombre", "Lista los equipos del empleado con nombre Persona Prueba",
            "Matched", "EquiposPorNombreEmpleado", "Persona Prueba"),
        ("Quién tiene el equipo", "¿Quién tiene asignado el equipo con Service Tag DEMO-01?",
            "Matched", "EquipoPorServiceTag", "DEMO-01"),
        ("Nómina con etiqueta completa", "Busca al empleado por número de nómina: 123",
            "Matched", "EmpleadoPorNomina", "123"),

        ("Tag inválido", "Busca el equipo por Service Tag DEMO 01",
            "Clarification", null, null),
        ("Intento de SQL en identificador", "Busca el equipo por Service Tag A001'; DROP TABLE Equipos;--",
            "Clarification", null, null),
        ("Intento de condición en nómina", "Busca empleado por nómina 1 OR 1=1",
            "Clarification", null, null),
        ("Nómina fuera de rango", "Busca empleado por nómina 999999999999",
            "Clarification", null, null),
        ("Nómina negativa", "Busca empleado por nómina -1",
            "Clarification", null, null),
        ("Comodín en nombre", "Busca empleado por nombre %",
            "Clarification", null, null),
        ("Nombre demasiado corto", "Busca empleado por nombre A",
            "Clarification", null, null),
        ("Búsqueda sin valor", "Busca al empleado por nómina",
            "Clarification", null, null),
        ("Búsqueda no estructurada", "Busca al empleado Persona Prueba",
            "Clarification", null, null),
        ("Pregunta vacía", "", "Clarification", null, null),
        ("Pregunta demasiado larga", new string('A', 1001), "Clarification", null, null),

        ("Conteo no es búsqueda local", "¿Cuántos equipos tenemos?",
            "NotDetected", null, null),
        ("Listado general no es búsqueda individual", "Muéstrame los equipos disponibles",
            "NotDetected", null, null),
        ("Historial con Service Tag no es búsqueda local", "¿Cuántos Service Tag diferentes aparecen en el historial?",
            "NotDetected", null, null),
        ("Estadística de empleados", "¿Cuántos empleados activos tenemos?",
            "NotDetected", null, null)
        };

        foreach (var item in cases)
        {
            var result = LocalLookupPlanner.Parse(item.Question);
            string expected = string.Join("|", item.Status, item.Kind ?? "", item.Value ?? "");
            string actual = string.Join("|", result.Status.ToString(),
                result.Request?.Kind.ToString() ?? "", result.Request?.Value ?? "");

            Add(item.Name, expected, actual, expected == actual);
        }

        // Validación de las plantillas, sin abrir conexiones.
        using var payrollCommand = LocalLookupPlanner.BuildCommand(
            new LocalLookupRequest(LocalLookupKind.EmpleadoPorNomina, "123"));
        Add("Nómina: tipo entero", "Int:123",
            $"{payrollCommand.Parameters[0].SqlDbType}:{payrollCommand.Parameters[0].Value}",
            payrollCommand.Parameters.Count == 1 &&
            payrollCommand.Parameters[0].SqlDbType == SqlDbType.Int &&
            payrollCommand.Parameters[0].Value is int p && p == 123);

        using var tagCommand = LocalLookupPlanner.BuildCommand(
            new LocalLookupRequest(LocalLookupKind.EquipoPorServiceTag, "DEMO-01"));
        Add("Service Tag: parámetro tipado", "VarChar:50",
            $"{tagCommand.Parameters[0].SqlDbType}:{tagCommand.Parameters[0].Size}",
            tagCommand.Parameters[0].SqlDbType == SqlDbType.VarChar &&
            tagCommand.Parameters[0].Size == 50 &&
            tagCommand.Parameters[0].ParameterName == "@tag" &&
            !tagCommand.CommandText.Contains("DEMO-01"));

        using var anotherTag = LocalLookupPlanner.BuildCommand(
            new LocalLookupRequest(LocalLookupKind.EquipoPorServiceTag, "OTRO-99"));
        Add("SQL fijo para distintos valores", "mismo SQL",
            tagCommand.CommandText == anotherTag.CommandText ? "mismo SQL" : "distinto SQL",
            tagCommand.CommandText == anotherTag.CommandText);

        using var nameCommand = LocalLookupPlanner.BuildCommand(
            new LocalLookupRequest(LocalLookupKind.EmpleadoPorNombre, "José D'Angelo"));
        Add("Nombre en parámetro, no en SQL", "%José D'Angelo%",
            nameCommand.Parameters[0].Value.ToString()!,
            nameCommand.Parameters[0].SqlDbType == SqlDbType.VarChar &&
            nameCommand.Parameters[0].Size == 152 &&
            (string)nameCommand.Parameters[0].Value == "%José D'Angelo%" &&
            !nameCommand.CommandText.Contains("José D'Angelo"));

        var byName = new LocalLookupRequest(
            LocalLookupKind.EquiposPorNombreEmpleado, "Persona Prueba");
        using var resolveCommand = LocalLookupPlanner.BuildCommand(byName);
        Add("Equipos por nombre: resolver primero identidad", "empleados primero",
            resolveCommand.CommandText.Contains("FROM agenteia.Empleados") ? "empleados primero" : "otro origen",
            byName.ResolveEmployeeFirst &&
            resolveCommand.CommandText.Contains("FROM agenteia.Empleados") &&
            !resolveCommand.CommandText.Contains("FROM agenteia.EquiposDetalle"));

        using var equipmentCommand = LocalLookupPlanner.BuildCommand(
            new LocalLookupRequest(LocalLookupKind.EquiposPorNominaEmpleado, "123"));
        Add("Relación por nómina confirmada", "equipos detalle",
            equipmentCommand.CommandText.Contains("FROM agenteia.EquiposDetalle") ? "equipos detalle" : "otro origen",
            equipmentCommand.CommandText.Contains("Payroll_Asignado = @payroll") &&
            equipmentCommand.CommandText.Contains("FROM agenteia.EquiposDetalle") &&
            equipmentCommand.Parameters[0].Value is int ep && ep == 123);

        bool limitOk = LocalLookupPlanner.MaxRows == 20 &&
            new[] { payrollCommand, tagCommand, nameCommand, resolveCommand, equipmentCommand }
            .All(c => c.CommandText.StartsWith("SELECT TOP (21) "));
        Add("Límite de 20 resultados, 21 para detectar exceso", "21 y máximo 20",
            limitOk ? "21 y máximo 20" : "límite incorrecto", limitOk);

        Add("Todos los comandos desconectados", "sin conexión",
            tagCommand.Connection is null && payrollCommand.Connection is null ? "sin conexión" : "con conexión",
            new[] { payrollCommand, tagCommand, nameCommand, resolveCommand, equipmentCommand }
            .All(c => c.Connection is null));

        bool invalidBlocked = false;
        try
        {
            using var invalid = LocalLookupPlanner.BuildCommand(
                new LocalLookupRequest(LocalLookupKind.EmpleadoPorNomina, "1 OR 1=1"));
        }
        catch (ArgumentException)
        {
            invalidBlocked = true;
        }
        Add("Bloqueo de solicitud local inválida", "True", invalidBlocked.ToString(), invalidBlocked);

        foreach (var domain in new[] { "equipos_detalle", "empleados" })
        {
            bool enabled = KnowledgeRegistry.Exists(domain);
            Add($"Dominio generativo aún deshabilitado: {domain}",
                "False", enabled.ToString(), !enabled);
        }

        return Ok(new
        {
            total = results.Count,
            passed,
            failed = results.Count - passed,
            results
        });
    }
    [Authorize]
    public IActionResult LocalAccess(
    [FromServices] IConfiguration configuration,
    [FromServices] IWebHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        if (User.Identity?.IsAuthenticated != true ||
            string.IsNullOrWhiteSpace(User.FindFirstValue(ClaimTypes.NameIdentifier)))
            return Forbid();

        Response.Headers["Cache-Control"] = "no-store";
        return Ok(new
        {
            userId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            allowed = AgentLocalAccess.IsAllowed(User, configuration)
        });
    }

    // Ruta explícita: si no existe coincidencia local se solicita aclaración.
    // No hay fallback hacia Groq.
    [HttpPost("lookup")]
    [Authorize(Policy = AgentLocalAccess.PolicyName)]
    public async Task<IActionResult> Lookup(
        [FromBody] QuestionRequestDto request,
        [FromServices] LocalLookupService localLookup,
        [FromServices] IWebHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        if (request is null)
            return BadRequest();

        Guid conversationId = request.ConversationId ?? Guid.NewGuid();
        if (conversationId == Guid.Empty)
            return BadRequest();

        // Evitar que se almacenen en caché HTTP respuestas con datos personales.
        Response.Headers["Cache-Control"] = "no-store";

        try
        {
            var result = await localLookup.LookupAsync(
                User, request.Question, conversationId, cancellationToken);

            if (result.Status == "unavailable")
                return StatusCode(503, result);

            return Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }


}