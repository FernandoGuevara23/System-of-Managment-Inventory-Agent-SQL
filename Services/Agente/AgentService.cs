using System.Diagnostics;
using TRG2._0_VNET.DTOs.Agent;

namespace TRG2._0_VNET.Services.Agente;

public class AgentService
{
    private readonly SqlGeneratorService _generator;
    private readonly SqlValidator _validator;
    private readonly SqlExecutor _executor;
    private readonly ResponseService _responseService;
    private readonly ConversationMemoryService _memory;
    private readonly KnowledgeSelectorService _selector;
    private readonly ILogger<AgentService> _logger;

    public AgentService(
        SqlGeneratorService generator,
        SqlValidator validator,
        SqlExecutor executor,
        ResponseService responseService,
        ConversationMemoryService memory,
        KnowledgeSelectorService selector,
        ILogger<AgentService> logger)
    {
        _generator = generator;
        _validator = validator;
        _executor = executor;
        _responseService = responseService;
        _memory = memory;
        _selector = selector;
        _logger = logger;
    }

    public async Task<AgentResponseDto> AskAsync(
        string question,
        string userId,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        var response = new AgentResponseDto
        {
            Question = question,
            ConversationId = conversationId
        };

        // Función local para finalizar la respuesta.
        AgentResponseDto Finish(
            string status,
            string message)
        {
            stopwatch.Stop();

            response.Status = status;
            response.Message = message;
            response.TotalTimeMs = stopwatch.ElapsedMilliseconds;

            return response;
        }

        // 1. Recuperar memoria conversacional.
        var previousContext = _memory.Get(
            userId,
            conversationId
        );

        // 2. Seleccionar conocimiento relevante.
        var domains = await _selector.SelectAsync(
            question,
            previousContext?.Domain,
            cancellationToken
        );

        // 3. Resolver ausencia de dominio.
        if (domains.Count == 0)
        {
            return Finish(
                "clarification",
                "No pude identificar el módulo de tu consulta. " +
                "¿Te refieres al inventario o a los movimientos?"
            );
        }

        // 4. Resolver ambigüedad entre dominios.
        if (domains.Count > 1)
        {
            return Finish(
                "clarification",
                "Tu pregunta hace referencia a varios módulos. " +
                "Por favor, especifica cuál deseas consultar."
            );
        }

        // 5. Comprobar dominio autorizado.
        string domain = domains[0].Id;

        if (!KnowledgeRegistry.Exists(domain))
        {
            return Finish(
                "rejected",
                "El dominio seleccionado no está autorizado."
            );
        }

        var definition = KnowledgeRegistry.Get(domain);
        domain = definition.Id;
        response.Domain = domain;

        // 6. Generar SQL. El generador resuelve primero el intervalo
        // temporal, si existe, y fija sus parámetros en el backend.
        var generation = await _generator.GenerateAsync(
            domain,
            question,
            previousContext,
            cancellationToken
        );

        response.Intent = generation.Intent;

        // 7. Comprobar intención.
        // La aclaración temporal determinista evita consultar Groq
        // y no actualiza la memoria de la última consulta exitosa.
        if (generation.Status == "clarification")
        {
            string message = generation.Intent ==
                TemporalRequestPolicy.ClarificationIntent
                ? TemporalRequestPolicy.ClarificationMessage
                : "Necesito más información para resolver tu consulta.";

            return Finish("clarification", message);
        }

        if (generation.Status == "rejected")
        {
            _logger.LogWarning(
                "Generación rechazada para el dominio {Domain}.",
                domain);

            return Finish(
                "rejected",
                "La consulta generada no cumple la política autorizada."
            );
        }

        if (generation.Status != "query")
        {
            return Finish(
                generation.Status,
                "No puedo resolver esa solicitud con los datos autorizados."
            );
        }

        // 8. Validar SQL y parámetros definitivos contra el dominio.
        var validation = _validator.Validate(
            domain,
            generation.Sql,
            generation.Parameters
        );

        if (!validation.IsValid)
        {
            _logger.LogWarning(
                "Dominio: {Domain}. Motivo: {Reason}",
                domain,
                validation.Message
            );

            _logger.LogWarning(
                "SQL rechazado: {Sql}",
                generation.Sql
            );

            return Finish(
                "rejected",
                "La consulta no cumple la política SQL autorizada."
            );
        }

        // 9. Ejecutar. SqlExecutor valida de nuevo y crea DateTime.
        var result = await _executor.ExecuteAsync(
            domain,
            generation.Sql!,
            generation.Parameters,
            cancellationToken
        );

        response.Data = result;

        // 10. Construir respuesta usando datos de SQL.
        // El formato narrativo temporal se abordará en la etapa 12.6.
        string messageFromData = _responseService.BuildResponse(
            domain,
            generation,
            result
        );

        // 11. Guardar memoria únicamente tras una ejecución exitosa.
        // Si hubo intervalo, se conservan los valores reales que
        // fijó el backend, no los que propuso el LLM.
        _memory.Save(
            userId,
            conversationId,
            new ConversationContextDto
            {
                Domain = domain,
                LastQuestion = question,
                LastSql = generation.Sql!,
                Parameters = generation.Parameters.ToDictionary(
                    p => p.Key,
                    p => p.Value.Clone(),
                    StringComparer.OrdinalIgnoreCase
                )
            }
        );

        // 12. Finalizar.
        return Finish(
            "success",
            messageFromData
        );
    }
}
