/*using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRG2._0_VNET.DTOs.Agente;
using TRG2._0_VNET.Services.Agente;
using System.Security.Claims;
using System.Text.Json;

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
}*/