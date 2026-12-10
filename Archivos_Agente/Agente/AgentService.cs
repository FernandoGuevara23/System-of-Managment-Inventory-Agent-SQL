using System.Diagnostics;
using TRG2._0_VNET.DTOs.Agente;

namespace TRG2._0_VNET.Services.Agente;

public class AgentService
{
    private readonly SqlGeneratorService _generator;
    private readonly SqlValidator _validator;
    private readonly SqlExecutor _executor;
    private readonly ResponseService _responseService;
    private readonly ConversationMemoryService _memory;

    public AgentService(
        SqlGeneratorService generator,
        SqlValidator validator,
        SqlExecutor executor,
        ResponseService responseService, ConversationMemoryService memory)

    {
        _generator = generator;
        _validator = validator;
        _executor = executor;
        _responseService = responseService;
        _memory = memory;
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

        // 1. Recuperar contexto anterior.
        var previousContext = _memory.Get(
            userId,
            conversationId
        );

        // 2. Generar SQL considerando la conversación.
        var generation = await _generator.GenerateAsync(
            question,
            previousContext,
            cancellationToken
        );

        response.Intent = generation.Intent;

        // 3. Comprobar si es una consulta válida.
        if (generation.Status != "query")
        {
            response.Status = generation.Status;

            response.Message =
                generation.Status == "clarification"
                ? "Necesito más información para resolver tu consulta."
                : "No puedo resolver esa solicitud con los datos autorizados.";

            response.TotalTimeMs =
                stopwatch.ElapsedMilliseconds;

            return response;
        }

        // 4. Validar la consulta.
        var validation = _validator.Validate(
            generation.Sql,
            generation.Parameters
        );

        if (!validation.IsValid)
        {
            response.Status = "rejected";

            response.Message =
                "La consulta no cumple la política de seguridad.";

            response.TotalTimeMs =
                stopwatch.ElapsedMilliseconds;

            return response;
        }

        // 5. Recuperar información real.
        var result = await _executor.ExecuteAsync(
            generation.Sql!,
            generation.Parameters,
            cancellationToken
        );

        // 6. Construir respuesta.
        response.Status = "success";
        response.Data = result;

        response.Message =
            _responseService.BuildResponse(result);

        // 7. Actualizar memoria únicamente tras el éxito.
        _memory.Save(
            userId,
            conversationId,
            new ConversationContextDto
            {
                LastQuestion = question,

                LastSql = generation.Sql!,

                Parameters = generation.Parameters
                    .ToDictionary(
                        p => p.Key,
                        p => p.Value.Clone()
                    )
            }
        );

        stopwatch.Stop();

        response.TotalTimeMs =
            stopwatch.ElapsedMilliseconds;

        return response;
    }
}